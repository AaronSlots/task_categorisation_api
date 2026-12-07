using TaskCategorisation.Api.Auth;
using TaskCategorisation.Api.Data;
using TaskCategorisation.Api.Models;

namespace TaskCategorisation.Api.Calendar;

/// <summary>Keeps tasks and their calendar events in step. A calendar failure never fails the task operation itself.</summary>
public interface ITaskCalendarSync
{
    /// <summary>Pushes the saved task's schedule to the calendar according to the request's addToCalendar flag.</summary>
    Task<TaskItem> PushAsync(AuthResult user, TaskItem task, bool? addToCalendar, CancellationToken ct);

    /// <summary>Reconciles the task with its event. The most recent change wins: a newer event time replaces the task's schedule, a newer task schedule is pushed to the event. An event deleted in the calendar is unlinked.</summary>
    Task<TaskItem> PullAsync(AuthResult user, TaskItem task, CancellationToken ct);

    Task<IReadOnlyList<TaskItem>> PullAsync(AuthResult user, IReadOnlyList<TaskItem> tasks, CancellationToken ct);

    /// <summary>Best effort removal of the task's event.</summary>
    Task RemoveAsync(AuthResult user, TaskItem task, CancellationToken ct);
}

public sealed class TaskCalendarSync(ICalendarService calendar, ITaskRepository tasks) : ITaskCalendarSync
{
    private const int DefaultMinutes = 30;
    private const int MaxParallel = 5;

    public async Task<TaskItem> PushAsync(AuthResult user, TaskItem task, bool? addToCalendar, CancellationToken ct)
    {
        var hasEvent = task.CalendarEventId is not null;
        var wanted = (addToCalendar ?? hasEvent) && task.ScheduledAt is not null;
        try
        {
            if (!wanted)
            {
                if (hasEvent) await RemoveAndUnlinkAsync(user, task, ct);
                return task;
            }

            var minutes = task.DurationMinutes ?? DefaultMinutes;
            var result = hasEvent
                ? await calendar.UpdateAsync(user, task.CalendarEventId!, task.Title, task.ScheduledAt!.Value, minutes, ct)
                : null;
            result ??= await calendar.CreateAsync(user, task.Title, task.ScheduledAt!.Value, minutes, ct);
            await tasks.SetCalendarAsync(user.UserId, task.Id, result.Id, result.WebLink, ct);
            task.CalendarEventId = result.Id;
            task.CalendarWebLink = result.WebLink;
        }
        catch (Exception ex) when (ex is CalendarAccessException or CalendarException)
        {
            task.CalendarSyncError = ex.Message;
        }

        return task;
    }

    public async Task<TaskItem> PullAsync(AuthResult user, TaskItem task, CancellationToken ct)
    {
        if (task.CalendarEventId is null) return task;
        try
        {
            var found = await calendar.GetAsync(user, task.CalendarEventId, ct);
            if (found is null)
            {
                // Deleted in Outlook: keep the task and its last schedule, drop the dead link.
                await tasks.SetCalendarAsync(user.UserId, task.Id, null, null, ct);
                task.CalendarEventId = null;
                task.CalendarWebLink = null;
                return task;
            }

            var minutes = (int)Math.Clamp(Math.Round((found.End - found.Start).TotalMinutes), 1, 1440);
            if (task.ScheduledAt?.UtcDateTime != found.Start.UtcDateTime || task.DurationMinutes != minutes)
            {
                // The most recent change wins: the task if it was changed after the event (for example a push that failed), otherwise the calendar.
                if (task.ScheduledAt is { } scheduledAt && task.ScheduleModifiedAt is { } localModified
                    && found.LastModified is { } eventModified && localModified > eventModified)
                {
                    var pushed = await calendar.UpdateAsync(user, task.CalendarEventId, task.Title, scheduledAt, task.DurationMinutes ?? DefaultMinutes, ct);
                    if (pushed is not null) found = pushed;
                }
                else
                {
                    var modifiedAt = found.LastModified ?? DateTimeOffset.UtcNow;
                    await tasks.SetScheduleAsync(user.UserId, task.Id, found.Start, minutes, modifiedAt, ct);
                    task.ScheduledAt = found.Start;
                    task.DurationMinutes = minutes;
                    task.ScheduleModifiedAt = modifiedAt;
                }
            }

            if (found.WebLink != task.CalendarWebLink)
            {
                await tasks.SetCalendarAsync(user.UserId, task.Id, task.CalendarEventId, found.WebLink, ct);
                task.CalendarWebLink = found.WebLink;
            }
        }
        catch (Exception ex) when (ex is CalendarAccessException or CalendarException)
        {
            task.CalendarSyncError = ex.Message;
        }

        return task;
    }

    public async Task<IReadOnlyList<TaskItem>> PullAsync(AuthResult user, IReadOnlyList<TaskItem> items, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(MaxParallel);
        await Task.WhenAll(items.Where(t => t.CalendarEventId is not null).Select(async task =>
        {
            await gate.WaitAsync(ct);
            try { await PullAsync(user, task, ct); }
            finally { gate.Release(); }
        }));
        return items;
    }

    public async Task RemoveAsync(AuthResult user, TaskItem task, CancellationToken ct)
    {
        if (task.CalendarEventId is null) return;
        try
        {
            await calendar.DeleteAsync(user, task.CalendarEventId, ct);
        }
        catch (Exception ex) when (ex is CalendarAccessException or CalendarException)
        {
            // The task is being deleted anyway; the user can remove the event in Outlook.
        }
    }

    private async Task RemoveAndUnlinkAsync(AuthResult user, TaskItem task, CancellationToken ct)
    {
        await calendar.DeleteAsync(user, task.CalendarEventId!, ct);
        await tasks.SetCalendarAsync(user.UserId, task.Id, null, null, ct);
        task.CalendarEventId = null;
        task.CalendarWebLink = null;
    }
}
