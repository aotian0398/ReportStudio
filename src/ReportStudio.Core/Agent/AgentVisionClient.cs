namespace ReportStudio.Agent;

/// <summary>
/// The optional vision model client used to read reference images (dashboard screenshots or
/// Figma PNG exports). Registered as its own scoped service so it can point at a different model
/// / provider than the text chat model; <see cref="Configured"/> is false when no vision model is
/// available and image import is unavailable.
/// </summary>
public sealed class AgentVisionClient
{
    public AgentVisionClient(IChatCompletionClient client, string model, bool configured)
    {
        Client = client;
        Model = model ?? "";
        Configured = configured;
    }

    public IChatCompletionClient Client { get; }
    public string Model { get; }
    public bool Configured { get; }
}
