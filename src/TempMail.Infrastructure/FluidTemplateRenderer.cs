using System.Text.Json;
using Fluid;
using TempMail.Domain;

namespace TempMail.Infrastructure;

/// <summary>Liquid (Shopify syntax) rendering via Fluid.</summary>
public sealed class FluidTemplateRenderer : ITemplateRenderer
{
    private static readonly FluidParser Parser = new();
    public string Render(string template, string? jsonModel)
    {
        if (!Parser.TryParse(template ?? "", out var compiled, out var error))
            throw new DomainException($"Liquid parse error: {error}");

        var ctx = new TemplateContext
        {
            MaxSteps = 1_000_000,          // stops runaway loops like (1..1000000000)
            MaxOutputSize = 5 * 1024 * 1024,
        };
        if (!string.IsNullOrWhiteSpace(jsonModel))
        {
            JsonElement root;
            try { root = JsonDocument.Parse(jsonModel).RootElement; }
            catch (JsonException ex) { throw new DomainException($"Model is not valid JSON: {ex.Message}"); }
            if (root.ValueKind != JsonValueKind.Object) throw new DomainException("Model must be a JSON object.");
            foreach (var p in root.EnumerateObject()) ctx.SetValue(p.Name, Convert(p.Value));
        }
        try { return compiled.Render(ctx); }
        catch (InvalidOperationException ex) { throw new DomainException($"Template stopped: {ex.Message}"); }
    }

    private static object? Convert(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().ToDictionary(p => p.Name, p => Convert(p.Value)),
        JsonValueKind.Array => e.EnumerateArray().Select(Convert).ToList(),
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.TryGetInt64(out var l) ? l : e.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };
}
