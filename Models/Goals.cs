using System.ComponentModel.DataAnnotations;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Abstractions;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Attributes;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Resolvers;
using Newtonsoft.Json.Serialization;

namespace TaskCategorisation.Api.Models;

public static class GoalStatuses
{
    public static readonly string[] All = ["active", "completed", "archived"];
}

[OpenApiExample(typeof(GoalRequestExample))]
public sealed class GoalRequest
{
    [OpenApiProperty(Description = "ID of an existing, non-deleted role of the caller that owns this goal.", Nullable = false)]
    public Guid RoleId { get; set; }

    [OpenApiProperty(Description = "Goal title, 1-200 characters.", Nullable = false)]
    [Required(AllowEmptyStrings = false), StringLength(200, MinimumLength = 1)]
    public string Title { get; set; } = "";

    [OpenApiProperty(Description = "Goal status: active, completed or archived.", Default = "active", Nullable = false)]
    [Required, RegularExpression("^(active|completed|archived)$", ErrorMessage = "Status must be active, completed or archived.")]
    public string Status { get; set; } = "active";

    [OpenApiProperty(Description = "Optional target date and time (ISO 8601 with offset).", Nullable = true)]
    public DateTimeOffset? TargetDate { get; set; }
}

public sealed class Goal
{
    [OpenApiProperty(Description = "Server-generated goal ID.")]
    public Guid Id { get; set; }

    [OpenApiProperty(Description = "ID of the role that owns this goal.")]
    public Guid RoleId { get; set; }

    [OpenApiProperty(Description = "Goal title.")]
    public string Title { get; set; } = "";

    [OpenApiProperty(Description = "Goal status: active, completed or archived.")]
    public string Status { get; set; } = "";

    [OpenApiProperty(Description = "Optional target date and time.", Nullable = true)]
    public DateTimeOffset? TargetDate { get; set; }
}

public sealed class GoalRequestExample : OpenApiExample<GoalRequest>
{
    public override IOpenApiExample<GoalRequest> Build(NamingStrategy namingStrategy = null!)
    {
        Examples.Add(OpenApiExampleResolver.Resolve("goal", new GoalRequest
        {
            RoleId = Guid.Parse("3f2c1d4e-8a7b-4c6d-9e5f-0a1b2c3d4e5f"),
            Title = "Plan the summer holiday",
            Status = "active",
            TargetDate = new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero),
        }, namingStrategy));
        return this;
    }
}
