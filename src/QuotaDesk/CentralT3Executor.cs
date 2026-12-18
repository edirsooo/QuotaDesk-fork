namespace AIUsageMonitor;

// T3 v0.1.16 routes. Never derive the executor from the WebView host alone.
internal static class T3Executor
{
    internal static Guid? Read(string? source, Uri? origin)
    {
        if (origin == null || !Uri.TryCreate(source, UriKind.Absolute, out var uri)
            || uri.GetLeftPart(UriPartial.Authority) != origin.GetLeftPart(UriPartial.Authority)) return null;
        var parts = uri.AbsolutePath.Trim('/').Split('/');
        var index = parts.Length switch
        {
            2 => 0,
            4 when parts[0] == "linked" && Guid.TryParseExact(parts[1], "D", out _) => 2,
            _ => -1
        };
        return index >= 0 && parts[^1].Length > 0 && Guid.TryParseExact(parts[index], "D", out var id)
            && id != Guid.Empty ? id : null;
    }
}

internal sealed partial class CentralT3Host
{
    internal event Action<Guid?>? ExecutorChanged;
}

internal sealed partial class CentralForm
{
    private Guid? _macEnvironment, _localEnvironment, _macRoute, _localRoute;
    private bool _readingEnvironment;

    private async Task IdentifyEnvironmentsAsync()
    {
        if (_readingEnvironment || T3ProfileRoot != null || _settings.Volatile) return;
        _readingEnvironment = true;
        try
        {
            _localEnvironment = CentralT3Discovery.LocalEnvironment();
            if (_macEnvironment == null && UsesT3Mac && CentralT3Policy.EnvironmentHostOf(T3MacUrl) != null)
                _macEnvironment = (await CentralT3Discovery.DescribeAsync(new Uri(T3MacUrl), CancellationToken.None)).EnvironmentId;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException
            or System.Text.Json.JsonException or InvalidOperationException or FormatException or IOException) { }
        finally
        {
            _readingEnvironment = false;
            if (!IsDisposed) _strip.Invalidate();
        }
    }

    internal string ExecutorTitle(CentralTab tab)
    {
        var id = tab.Id switch { T3Id => _localRoute, T3MacId => _macRoute, _ => null };
        if (id == null) return tab.Title;
        if (id == _localEnvironment && id != _macEnvironment) return CentralT3Guide.LocalName;
        if (id == _macEnvironment && id != _localEnvironment) return CentralT3Guide.MacName;
        return "T3 · Remoto";
    }
}
