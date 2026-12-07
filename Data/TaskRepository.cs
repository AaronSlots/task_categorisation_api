using Dapper;
using TaskCategorisation.Api.Models;

namespace TaskCategorisation.Api.Data;

public interface ITaskRepository
{
    Task<IReadOnlyList<TaskItem>> ListAsync(Guid userId, Guid? goalId, string? status, bool? isUrgent, bool? isImportant, CancellationToken ct);
    Task<int> CountAsync(Guid userId, CancellationToken ct);
    Task<TaskItem?> GetAsync(Guid userId, Guid id, CancellationToken ct);
    Task<(WriteResult Result, TaskItem? Task)> CreateAsync(Guid userId, TaskRequest request, CancellationToken ct);
    Task<(WriteResult Result, TaskItem? Task)> UpdateAsync(Guid userId, Guid id, TaskRequest request, CancellationToken ct);
    Task<WriteResult> DeleteAsync(Guid userId, Guid id, CancellationToken ct);
    Task SetCalendarAsync(Guid userId, Guid id, string? eventId, string? webLink, CancellationToken ct);
    Task SetScheduleAsync(Guid userId, Guid id, DateTimeOffset scheduledAt, int durationMinutes, DateTimeOffset modifiedAt, CancellationToken ct);
}

public sealed class TaskRepository(ISqlConnectionFactory factory) : ITaskRepository
{
    private const string Columns =
        "id AS Id, goal_id AS GoalId, title AS Title, is_urgent AS IsUrgent, is_important AS IsImportant, status AS Status,         scheduled_at AS ScheduledAt, due_at AS DueAt, " +
                "duration_minutes AS DurationMinutes, calendar_event_id AS CalendarEventId, calendar_web_link AS CalendarWebLink, schedule_modified_at AS ScheduleModifiedAt";

    private const string ActiveGoalExistsOrNone =
        "(@GoalId IS NULL OR EXISTS (SELECT 1 FROM dbo.goals g WHERE g.user_id = @userId AND g.id = @GoalId AND g.deleted_at IS NULL))";

    public async Task<int> CountAsync(Guid userId, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM dbo.tasks WHERE user_id = @userId AND deleted_at IS NULL", new { userId }, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<TaskItem>> ListAsync(Guid userId, Guid? goalId, string? status, bool? isUrgent, bool? isImportant, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        var rows = await connection.QueryAsync<TaskItem>(new CommandDefinition(
            $"""
            SELECT {Columns} FROM dbo.tasks
            WHERE user_id = @userId AND deleted_at IS NULL
              AND (@goalId IS NULL OR goal_id = @goalId)
              AND (@status IS NULL OR status = @status)
              AND (@isUrgent IS NULL OR is_urgent = @isUrgent)
              AND (@isImportant IS NULL OR is_important = @isImportant)
            ORDER BY due_at, title
            """,
            new { userId, goalId, status, isUrgent, isImportant }, cancellationToken: ct));
        return rows.AsList();
    }

    public async Task<TaskItem?> GetAsync(Guid userId, Guid id, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        return await connection.QuerySingleOrDefaultAsync<TaskItem>(new CommandDefinition(
            $"SELECT {Columns} FROM dbo.tasks WHERE user_id = @userId AND id = @id AND deleted_at IS NULL",
            new { userId, id }, cancellationToken: ct));
    }

    public async Task<(WriteResult Result, TaskItem? Task)> CreateAsync(Guid userId, TaskRequest request, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await using var connection = await factory.OpenAsync(ct);
        var rows = await connection.ExecuteAsync(new CommandDefinition(
            $"""
            INSERT INTO dbo.tasks (user_id, id, goal_id, title, is_urgent, is_important, status, scheduled_at, due_at, duration_minutes, schedule_modified_at)
            SELECT @userId, @id, @GoalId, @Title, @IsUrgent, @IsImportant, @Status, @ScheduledAt, @DueAt, @DurationMinutes,
                   CASE WHEN @ScheduledAt IS NULL THEN NULL ELSE SYSDATETIMEOFFSET() END
            WHERE {ActiveGoalExistsOrNone}
            """,
            new { userId, id, request.GoalId, request.Title, request.IsUrgent, request.IsImportant, request.Status, request.ScheduledAt, request.DueAt, request.DurationMinutes },
            cancellationToken: ct));
        return rows == 0 ? (WriteResult.InvalidReference, null) : (WriteResult.Ok, await GetAsync(userId, id, ct));
    }

    public async Task<(WriteResult Result, TaskItem? Task)> UpdateAsync(Guid userId, Guid id, TaskRequest request, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        var exists = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM dbo.tasks WHERE user_id = @userId AND id = @id AND deleted_at IS NULL",
            new { userId, id }, cancellationToken: ct));
        if (exists == 0)
        {
            return (WriteResult.NotFound, null);
        }

        var rows = await connection.ExecuteAsync(new CommandDefinition(
            $"""
            UPDATE dbo.tasks
            SET goal_id = @GoalId, title = @Title, is_urgent = @IsUrgent, is_important = @IsImportant,
                status = @Status, scheduled_at = @ScheduledAt, due_at = @DueAt, duration_minutes = @DurationMinutes,
                schedule_modified_at = CASE
                    WHEN ISNULL(scheduled_at, '0001-01-01') <> ISNULL(@ScheduledAt, '0001-01-01')
                      OR ISNULL(duration_minutes, -1) <> ISNULL(@DurationMinutes, -1) THEN SYSDATETIMEOFFSET()
                    ELSE schedule_modified_at END
            WHERE user_id = @userId AND id = @id AND deleted_at IS NULL AND {ActiveGoalExistsOrNone}
            """,
            new { userId, id, request.GoalId, request.Title, request.IsUrgent, request.IsImportant, request.Status, request.ScheduledAt, request.DueAt, request.DurationMinutes },
            cancellationToken: ct));
        return rows == 0 ? (WriteResult.InvalidReference, null) : (WriteResult.Ok, await GetAsync(userId, id, ct));
    }

    public async Task<WriteResult> DeleteAsync(Guid userId, Guid id, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        var rows = await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE dbo.tasks SET deleted_at = SYSDATETIMEOFFSET() WHERE user_id = @userId AND id = @id AND deleted_at IS NULL",
            new { userId, id }, cancellationToken: ct));
        return rows > 0 ? WriteResult.Ok : WriteResult.NotFound;
    }

    public async Task SetCalendarAsync(Guid userId, Guid id, string? eventId, string? webLink, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE dbo.tasks SET calendar_event_id = @eventId, calendar_web_link = @webLink WHERE user_id = @userId AND id = @id AND deleted_at IS NULL",
            new { userId, id, eventId, webLink }, cancellationToken: ct));
    }

    public async Task SetScheduleAsync(Guid userId, Guid id, DateTimeOffset scheduledAt, int durationMinutes, DateTimeOffset modifiedAt, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE dbo.tasks SET scheduled_at = @scheduledAt, duration_minutes = @durationMinutes, schedule_modified_at = @modifiedAt WHERE user_id = @userId AND id = @id AND deleted_at IS NULL",
            new { userId, id, scheduledAt, durationMinutes, modifiedAt }, cancellationToken: ct));
    }
}
