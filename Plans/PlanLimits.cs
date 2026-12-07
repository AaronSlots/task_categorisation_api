using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Attributes;
using TaskCategorisation.Api.Auth;
using TaskCategorisation.Api.Data;

namespace TaskCategorisation.Api.Plans;

/// <summary>How many of each item a plan allows. Null means unlimited.</summary>
public sealed class PlanLimits
{
    public static readonly PlanLimits Unlimited = new() { Plan = "unlimited" };

    /// <summary>The free plan: up to 2 roles, 3 goals and 10 tasks.</summary>
    public static readonly PlanLimits Free = new() { Plan = "free", MaxRoles = 2, MaxGoals = 3, MaxTasks = 10 };

    [OpenApiProperty(Description = "Name of the plan: 'free', a paid plan ('personal', 'family', 'organisation') or 'unlimited' when the deployment has no limits.", Nullable = false)]
    public string Plan { get; init; } = "";

    [OpenApiProperty(Description = "Maximum number of roles, or null for unlimited.", Nullable = true)]
    public int? MaxRoles { get; init; }

    [OpenApiProperty(Description = "Maximum number of goals, or null for unlimited.", Nullable = true)]
    public int? MaxGoals { get; init; }

    [OpenApiProperty(Description = "Maximum number of tasks, or null for unlimited.", Nullable = true)]
    public int? MaxTasks { get; init; }
}

/// <summary>Decides the limits that apply to a user. The core deployment has none; the pro deployment applies the free plan without a subscription.</summary>
public interface IPlanPolicy
{
    Task<PlanLimits> GetLimitsAsync(AuthResult user, CancellationToken ct);
}

public sealed class UnlimitedPlanPolicy : IPlanPolicy
{
    public Task<PlanLimits> GetLimitsAsync(AuthResult user, CancellationToken ct) => Task.FromResult(PlanLimits.Unlimited);
}

public enum PlanResource { Role, Goal, Task }

public sealed class PlanUsage
{
    [OpenApiProperty(Description = "Number of roles in use.", Nullable = false)]
    public int Roles { get; init; }

    [OpenApiProperty(Description = "Number of goals in use.", Nullable = false)]
    public int Goals { get; init; }

    [OpenApiProperty(Description = "Number of tasks in use.", Nullable = false)]
    public int Tasks { get; init; }
}

public sealed class PlanInfo
{
    [OpenApiProperty(Description = "The limits of the caller's plan.", Nullable = false)]
    public PlanLimits Limits { get; init; } = PlanLimits.Unlimited;

    [OpenApiProperty(Description = "What the caller currently uses. Deleted items do not count.", Nullable = false)]
    public PlanUsage Usage { get; init; } = new();
}

public interface IPlanGuard
{
    /// <summary>Returns a 403 problem when creating one more item would exceed the caller's plan, otherwise null.</summary>
    Task<IActionResult?> CheckCreateAsync(AuthResult user, PlanResource resource, CancellationToken ct);

    Task<PlanInfo> GetAsync(AuthResult user, CancellationToken ct);
}

public sealed class PlanGuard(IPlanPolicy policy, IRoleRepository roles, IGoalRepository goals, ITaskRepository tasks) : IPlanGuard
{
    public async Task<IActionResult?> CheckCreateAsync(AuthResult user, PlanResource resource, CancellationToken ct)
    {
        var limits = await policy.GetLimitsAsync(user, ct);
        var (max, name) = resource switch
        {
            PlanResource.Role => (limits.MaxRoles, "roles"),
            PlanResource.Goal => (limits.MaxGoals, "goals"),
            _ => (limits.MaxTasks, "tasks"),
        };
        if (max is not { } limit) return null;

        var used = resource switch
        {
            PlanResource.Role => await roles.CountAsync(user.UserId, ct),
            PlanResource.Goal => await goals.CountAsync(user.UserId, ct),
            _ => await tasks.CountAsync(user.UserId, ct),
        };
        return used < limit
            ? null
            : ApiResults.Problem(StatusCodes.Status403Forbidden, $"The {limits.Plan} plan allows {limit} {name}.",
                "Delete one or upgrade your plan to add more.");
    }

    public async Task<PlanInfo> GetAsync(AuthResult user, CancellationToken ct) => new()
    {
        Limits = await policy.GetLimitsAsync(user, ct),
        Usage = new PlanUsage
        {
            Roles = await roles.CountAsync(user.UserId, ct),
            Goals = await goals.CountAsync(user.UserId, ct),
            Tasks = await tasks.CountAsync(user.UserId, ct),
        },
    };
}
