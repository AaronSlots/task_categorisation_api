using Dapper;
using TaskCategorisation.Api.Models;

namespace TaskCategorisation.Api.Data;

public interface IRoleRepository
{
    Task<IReadOnlyList<Role>> ListAsync(Guid userId, CancellationToken ct);
    Task<int> CountAsync(Guid userId, CancellationToken ct);
    Task<Role?> GetAsync(Guid userId, Guid id, CancellationToken ct);
    Task<Role> CreateAsync(Guid userId, RoleRequest request, CancellationToken ct);
    Task<Role?> UpdateAsync(Guid userId, Guid id, RoleRequest request, CancellationToken ct);
    Task<WriteResult> DeleteAsync(Guid userId, Guid id, CancellationToken ct);
}

public sealed class RoleRepository(ISqlConnectionFactory factory) : IRoleRepository
{
    private const string Columns = "id AS Id, name AS Name, priority AS Priority";

    public async Task<int> CountAsync(Guid userId, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM dbo.roles WHERE user_id = @userId AND deleted_at IS NULL", new { userId }, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<Role>> ListAsync(Guid userId, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        var rows = await connection.QueryAsync<Role>(new CommandDefinition(
            $"SELECT {Columns} FROM dbo.roles WHERE user_id = @userId AND deleted_at IS NULL ORDER BY priority, name",
            new { userId }, cancellationToken: ct));
        return rows.AsList();
    }

    public async Task<Role?> GetAsync(Guid userId, Guid id, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        return await connection.QuerySingleOrDefaultAsync<Role>(new CommandDefinition(
            $"SELECT {Columns} FROM dbo.roles WHERE user_id = @userId AND id = @id AND deleted_at IS NULL",
            new { userId, id }, cancellationToken: ct));
    }

    public async Task<Role> CreateAsync(Guid userId, RoleRequest request, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await using var connection = await factory.OpenAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO dbo.roles (user_id, id, name, priority) VALUES (@userId, @id, @Name, @Priority)",
            new { userId, id, request.Name, request.Priority }, cancellationToken: ct));
        return new Role { Id = id, Name = request.Name, Priority = request.Priority };
    }

    public async Task<Role?> UpdateAsync(Guid userId, Guid id, RoleRequest request, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        var rows = await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE dbo.roles SET name = @Name, priority = @Priority WHERE user_id = @userId AND id = @id AND deleted_at IS NULL",
            new { userId, id, request.Name, request.Priority }, cancellationToken: ct));
        return rows == 0 ? null : new Role { Id = id, Name = request.Name, Priority = request.Priority };
    }

    public async Task<WriteResult> DeleteAsync(Guid userId, Guid id, CancellationToken ct)
    {
        await using var connection = await factory.OpenAsync(ct);
        var rows = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE dbo.roles SET deleted_at = SYSDATETIMEOFFSET()
            WHERE user_id = @userId AND id = @id AND deleted_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM dbo.goals g
                              WHERE g.user_id = @userId AND g.role_id = @id AND g.deleted_at IS NULL)
            """,
            new { userId, id }, cancellationToken: ct));
        if (rows > 0)
        {
            return WriteResult.Ok;
        }

        var exists = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM dbo.roles WHERE user_id = @userId AND id = @id AND deleted_at IS NULL",
            new { userId, id }, cancellationToken: ct));
        return exists > 0 ? WriteResult.Conflict : WriteResult.NotFound;
    }
}
