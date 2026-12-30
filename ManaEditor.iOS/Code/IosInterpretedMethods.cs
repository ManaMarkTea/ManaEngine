using System.Diagnostics.Tracing;

/// <summary>
/// Lists the methods the runtime could not take ready compiled, in Documents/interpreted.txt. An iPhone lets no app make
/// code as it runs, so these are interpreted, many times slower: one of them in the middle of a frame is worth finding.
/// On with MANA_LOG_INTERPRETED=1, in a build made with BUILD_ARGS=-p:EventSourceSupport=true.
/// </summary>
internal sealed class IosInterpretedMethods : EventListener
{
    private const string Runtime = "Microsoft-Windows-DotNETRuntime";
    private const EventKeywords JitKeyword = (EventKeywords)0x10;
    private const string MethodLoaded = "MethodLoadVerbose";

    private static IosInterpretedMethods? s_listener;
    private readonly StreamWriter _file;

    private IosInterpretedMethods(string path)
    {
        _file = new StreamWriter(path) { AutoFlush = true };
        // The base constructor may have shown the sources before the file was there.
        foreach (var source in EventSource.GetSources())
        {
            Listen(source);
        }
    }

    public static void Start(string documents)
    {
        if (Environment.GetEnvironmentVariable("MANA_LOG_INTERPRETED") == "1")
        {
            s_listener = new IosInterpretedMethods(Path.Combine(documents, "interpreted.txt"));
        }
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (_file != null)
        {
            Listen(source);
        }
    }

    private void Listen(EventSource source)
    {
        if (source.Name == Runtime)
        {
            EnableEvents(source, EventLevel.Verbose, JitKeyword);
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs written)
    {
        if (_file == null || written.EventName?.StartsWith(MethodLoaded, StringComparison.Ordinal) != true || written.PayloadNames is not { } names || written.Payload is not { } values)
        {
            return;
        }
        object? Value(string name)
        {
            var at = names.IndexOf(name);
            if (at < 0)
            {
                return null;
            }
            return values[at];
        }
        lock (_file)
        {
            _file.WriteLine($"{Environment.TickCount64}\t{Value("MethodFlags")}\t{Value("MethodSize")}\t{Value("MethodNamespace")}.{Value("MethodName")}\t{Value("MethodSignature")}");
        }
    }
}
