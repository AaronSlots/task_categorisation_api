using System.ComponentModel.DataAnnotations;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Abstractions;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Attributes;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Resolvers;
using Newtonsoft.Json.Serialization;

namespace TaskCategorisation.Api.Models;

[OpenApiExample(typeof(RoleRequestExample))]
public sealed class RoleRequest
{
    [OpenApiProperty(Description = "Role name, 1-200 characters.", Nullable = false)]
    [Required(AllowEmptyStrings = false), StringLength(200, MinimumLength = 1)]
    public string Name { get; set; } = "";

    [OpenApiProperty(Description = "Priority, 1 or higher. A lower number is a higher priority.", Nullable = false)]
    [Range(1, int.MaxValue)]
    public int Priority { get; set; }
}

public sealed class Role
{
    [OpenApiProperty(Description = "Server-generated role ID.")]
    public Guid Id { get; set; }

    [OpenApiProperty(Description = "Role name.")]
    public string Name { get; set; } = "";

    [OpenApiProperty(Description = "Priority. A lower number is a higher priority.")]
    public int Priority { get; set; }
}

public sealed class RoleRequestExample : OpenApiExample<RoleRequest>
{
    public override IOpenApiExample<RoleRequest> Build(NamingStrategy namingStrategy = null!)
    {
        Examples.Add(OpenApiExampleResolver.Resolve("role", new RoleRequest { Name = "Parent", Priority = 1 }, namingStrategy));
        return this;
    }
}

public sealed class RoleExample : OpenApiExample<Role>
{
    public override IOpenApiExample<Role> Build(NamingStrategy namingStrategy = null!)
    {
        Examples.Add(OpenApiExampleResolver.Resolve("role", new Role { Id = Guid.Parse("3f2c1d4e-8a7b-4c6d-9e5f-0a1b2c3d4e5f"), Name = "Parent", Priority = 1 }, namingStrategy));
        return this;
    }
}
