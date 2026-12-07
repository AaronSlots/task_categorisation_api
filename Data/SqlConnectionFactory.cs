using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace TaskCategorisation.Api.Data;

/// <summary>Outcome of a write that can fail for business reasons.</summary>
public enum WriteResult
{
    Ok,
    NotFound,
    /// <summary>A referenced role or goal does not exist for the caller or is deleted.</summary>
    InvalidReference,
    /// <summary>The record is still referenced by active child records.</summary>
    Conflict,
}

public interface ISqlConnectionFactory
{
    Task<SqlConnection> OpenAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Opens Azure SQL connections with Microsoft Entra authentication: the user-assigned managed identity when
/// running in Azure (AZURE_CLIENT_ID), otherwise the developer's default credential. SQL_CONNECTION_STRING
/// overrides everything for local databases.
/// </summary>
public sealed class SqlConnectionFactory : ISqlConnectionFactory
{
    private readonly string _connectionString;

    public SqlConnectionFactory(IConfiguration configuration)
    {
        if (configuration["SQL_CONNECTION_STRING"] is { Length: > 0 } explicitConnectionString)
        {
            _connectionString = explicitConnectionString;
            return;
        }

        var builder = new SqlConnectionStringBuilder
        {
            DataSource = Required(configuration, "SQL_SERVER"),
            InitialCatalog = Required(configuration, "SQL_DATABASE"),
            Encrypt = SqlConnectionEncryptOption.Mandatory,
            ConnectTimeout = 60,
        };

        if (configuration["AZURE_CLIENT_ID"] is { Length: > 0 } clientId)
        {
            builder.Authentication = SqlAuthenticationMethod.ActiveDirectoryManagedIdentity;
            builder.UserID = clientId;
        }
        else
        {
            builder.Authentication = SqlAuthenticationMethod.ActiveDirectoryDefault;
        }

        _connectionString = builder.ConnectionString;
    }

    public async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static string Required(IConfiguration configuration, string key) =>
        configuration[key] is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Application setting '{key}' is required.");
}
