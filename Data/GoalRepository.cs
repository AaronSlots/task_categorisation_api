using Dapper;
using TaskCategorisation.Api.Models;

namespace TaskCategorisation.Api.Data;

public interface IGoalRepository
{
    Task<IReadOnlyList<Goal>> ListAsync(Guid userId, Guid? roleId, string? status, CancellationToken ct);
    Task<int> CountAsync(Guid userId, CancellationToken ct);
    Task<Goal?> GetAsync(Guid userId, Guid id, CancellationToken ct);
    Task<(WriteResult Result, Goal? Goal)> CreateAsync(Guid userId, GoalRequest request, CancellationToken ct);
    Task<(WriteResult Result, Goal? Goal)> UpdateAsync(Guid userId, Guid id, GoalRequest request, CancellationToken ct);
    Task<WriteResult> DeleteAsync(Guid userId, Guid id, CancellationToken ct);
}

public sealed class GoalRepository(ISqlConnectionFactory factory) : IGoalRepository
{
    private const string Columns = "id AS Id, role_id AS RoleId, title AS Title, status AS Status, target_date AS TargetDate";

    private const string ActiveRoleExists =
        "EXISTS (SELECT 1 FROM dbo.roles r WHERE r.user_id = @userId AND r.id = @RoleId AND r.deleted_at IS NULL)";

    public async Task<int> CountAsync(Guid userId, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM dbo.goals WHERE user_id = @userId AND deleted_at IS NULL", new { userId }, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<Goal>> ListAsync(Guid userId, Guid? roleId, string? status, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        var rows = await connection.QueryAsync<Goal>(new CommandDefinition(
            $"""
            SELECT {Columns} FROM dbo.goals
            WHERE user_id = @userId AND deleted_at IS NULL
              AND (@roleId IS NULL OR role_id = @roleId)
              AND (@status IS NULL OR status = @status)
            ORDER BY title
            """,
            new { userId, roleId, status }, cancellationToken: ct));
        return rows.AsList();
    }

    public async Task<Goal?> GetAsync(Guid userId, Guid id, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        return await connection.QuerySingleOrDefaultAsync<Goal>(new CommandDefinition(
            $"SELECT {Columns} FROM dbo.goals WHERE user_id = @userId AND id = @id AND deleted_at IS NULL",
            new { userId, id }, cancellationToken: ct));
    }

    public async Task<(WriteResult Result, Goal? Goal)> CreateAsync(Guid userId, GoalRequest request, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await using var connection = await factory.OpenAsync(ct);
        var rows = await connection.ExecuteAsync(new CommandDefinition(
            $"""
            INSERT INTO dbo.goals (user_id, id, role_id, title, status, target_date)
            SELECT @userId, @id, @RoleId, @Title, @Status, @TargetDate
            WHERE {ActiveRoleExists}
            """,
            new { userId, id, request.RoleId, request.Title, request.Status, request.TargetDate }, cancellationToken: ct));
        return rows == 0 ? (WriteResult.InvalidReference, null) : (WriteResult.Ok, ToGoal(id, request));
    }

    public async Task<(WriteResult Result, Goal? Goal)> UpdateAsync(Guid userId, Guid id, GoalRequest request, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        var exists = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM dbo.goals WHERE user_id = @userId AND id = @id AND deleted_at IS NULL",
            new { userId, id }, cancellationToken: ct));
        if (exists == 0)
        {
            return (WriteResult.NotFound, null);
        }

        var rows = await connection.ExecuteAsync(new CommandDefinition(
            $"""
            UPDATE dbo.goals SET role_id = @RoleId, title = @Title, status = @Status, target_date = @TargetDate
            WHERE user_id = @userId AND id = @id AND deleted_at IS NULL AND {ActiveRoleExists}
            """,
            new { userId, id, request.RoleId, request.Title, request.Status, request.TargetDate }, cancellationToken: ct));
        return rows == 0 ? (WriteResult.InvalidReference, null) : (WriteResult.Ok, ToGoal(id, request));
    }

    public async Task<WriteResult> DeleteAsync(Guid userId, Guid id, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        var rows = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE dbo.goals SET deleted_at = SYSDATETIMEOFFSET()
            WHERE user_id = @userId AND id = @id AND deleted_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM dbo.tasks t
                              WHERE t.user_id = @userId AND t.goal_id = @id AND t.deleted_at IS NULL)
            """,
            new { userId, id }, cancellationToken: ct));
        if (rows > 0)
        {
            return WriteResult.Ok;
        }

        var exists = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM dbo.goals WHERE user_id = @userId AND id = @id AND deleted_at IS NULL",
            new { userId, id }, cancellationToken: ct));
        return exists > 0 ? WriteResult.Conflict : WriteResult.NotFound;
    }

    private static Goal ToGoal(Guid id, GoalRequest r) =>
        new() { Id = id, RoleId = r.RoleId, Title = r.Title, Status = r.Status, TargetDate = r.TargetDate };
}
