namespace DeviceCloud.Unit.Tests.ProtocolSamples;

/// <summary>One sample file of the protocol: the messages of one kind, in the order they are written.</summary>
internal sealed record ProtocolSample(string FileName, IReadOnlyList<object> Cases);

internal static class ProtocolMessageSamples
{
    public static IReadOnlyList<ProtocolSample> All => [];
}

internal sealed record ProblemSample(string Code, int ExpectedStatus, int Status, System.Text.Json.Nodes.JsonObject Body);

internal static class ProtocolProblemSamples
{
    public static Task<IReadOnlyList<ProblemSample>> BuildAsync() => Task.FromResult<IReadOnlyList<ProblemSample>>([]);
}

internal static class ProtocolSampleFiles
{
    /// <summary>File name to content.</summary>
    public static Task<IReadOnlyDictionary<string, string>> BuildAsync() =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
}
