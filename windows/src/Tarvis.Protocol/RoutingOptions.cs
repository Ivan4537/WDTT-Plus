namespace Tarvis.Protocol;

public sealed class RoutingOptions
{
    public string Mode { get; set; } = "all";
    public string[] Rules { get; set; } = [];
    public string Dns { get; set; } = "";
    public ApplicationRoutingOptions Applications { get; set; } = new();
    public override string ToString() => "RoutingOptions [protected]";
}

public sealed class ApplicationRoutingOptions
{
    public string Mode { get; set; } = "all";
    public string[] Paths { get; set; } = [];
    public override string ToString() => "ApplicationRoutingOptions [protected]";
}
