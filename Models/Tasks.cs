using System.ComponentModel.DataAnnotations;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Abstractions;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Attributes;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Resolvers;
using Newtonsoft.Json.Serialization;

namespace TaskCategorisation.Api.Models;

public static class TaskStatuses
{
    public static readonly string[] All = ["todo", "in_progress", "done"];
}

[OpenApiExample(typeof(TaskRequestExample))]
public sealed class TaskRequest
{
    [OpenApiProperty(Description = "Optional ID of an existing, non-deleted goal of the caller.", Nullable = true)]
    public Guid? GoalId { get; set; }

    [OpenApiProperty(Description = "Task title, 1-200 characters.", Nullable = false)]
    [Required(AllowEmptyStrings = false), StringLength(200, MinimumLength = 1)]
    public string Title { get; set; } = "";

    [OpenApiProperty(Description = "Whether the task is urgent (together with isImportant, selects the quadrant).", Nullable = false)]
    public bool IsUrgent { get; set; }

    [OpenApiProperty(Description = "Whether the task is important (together with isUrgent, selects the quadrant).", Nullable = false)]
    public bool IsImportant { get; set; }

    [OpenApiProperty(Description = "Task status: todo, in_progress or done.", Default = "todo", Nullable = false)]
    [Required, RegularExpression("^(todo|in_progress|done)$", ErrorMessage = "Status must be todo, in_progress or done.")]
    public string Status { get; set; } = "todo";

    [OpenApiProperty(Description = "Optional scheduled date and time (ISO 8601 with offset).", Nullable = true)]
    public DateTimeOffset? ScheduledAt { get; set; }

    [OpenApiProperty(Description = "Optional due date and time (ISO 8601 with offset).", Nullable = true)]
    public DateTimeOffset? DueAt { get; set; }
}

public sealed class TaskItem
{
    [OpenApiProperty(Description = "Server-generated task ID.")]
    public Guid Id { get; set; }

    [OpenApiProperty(Description = "ID of the goal this task belongs to, if any.", Nullable = true)]
    public Guid? GoalId { get; set; }

    [OpenApiProperty(Description = "Task title.")]
    public string Title { get; set; } = "";

    [OpenApiProperty(Description = "Whether the task is urgent.")]
    public bool IsUrgent { get; set; }

    [OpenApiProperty(Description = "Whether the task is important.")]
    public bool IsImportant { get; set; }

    [OpenApiProperty(Description = "Task status: todo, in_progress or done.")]
    public string Status { get; set; } = "";

    [OpenApiProperty(Description = "Scheduled date and time.", Nullable = true)]
    public DateTimeOffset? ScheduledAt { get; set; }

    [OpenApiProperty(Description = "Due date and time.", Nullable = true)]
    public DateTimeOffset? DueAt { get; set; }
}

public sealed class TaskRequestExample : OpenApiExample<TaskRequest>
{
    public override IOpenApiExample<TaskRequest> Build(NamingStrategy namingStrategy = null!)
    {
        Examples.Add(OpenApiExampleResolver.Resolve("task", new TaskRequest
        {
            GoalId = Guid.Parse("7b1e9a20-5c3d-4f68-8a47-2d9c0e1f3a4b"),
            Title = "Book the hotel",
            IsUrgent = false,
            IsImportant = true,
            Status = "todo",
            DueAt = new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero),
        }, namingStrategy));
        return this;
    }
}
