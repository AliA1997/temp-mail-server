namespace TempMail.Domain;

/// <summary>Renders Liquid email templates against a JSON model.</summary>
public interface ITemplateRenderer
{
    /// <exception cref="DomainException">Template does not parse or model is not valid JSON.</exception>
    string Render(string template, string? jsonModel);
}
