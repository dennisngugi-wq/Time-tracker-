using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Prs.Api;

/// <summary>Publishes every type in Prs.Contracts in the OpenAPI document, so the React app's
/// generated TypeScript types always cover the full shared contract (even for IResult endpoints).</summary>
public class ContractsSchemaFilter : IDocumentFilter
{
    public void Apply(OpenApiDocument doc, DocumentFilterContext ctx)
    {
        var types = typeof(Prs.Contracts.ProductivityMath).Assembly.GetExportedTypes()
            .Where(t => t.Namespace == "Prs.Contracts" && !t.IsAbstract && !t.IsGenericTypeDefinition && t.Name.EndsWith("Dto")
                        || t.Name is "EntrySaveResult" or "ImportResult" or "RowResult" or "ValidationProblem" or "EntrySuggestion" or "RightsUpdate");
        foreach (var t in types) ctx.SchemaGenerator.GenerateSchema(t, ctx.SchemaRepository);
    }
}
