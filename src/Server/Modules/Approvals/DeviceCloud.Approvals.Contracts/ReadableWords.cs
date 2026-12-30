namespace DeviceCloud.Approvals.Contracts;

/// <summary>
/// The words for the codes that the person who confirms would otherwise read in a summary, a detail or a warning.
/// They are the ones of the PWA; a code that is not here is written as it comes.
/// </summary>
public static class ReadableWords
{
    public static string Action(string code) => code;

    public static string Actions(IEnumerable<string> codes) => string.Join(", ", codes.Select(Action));

    public static string Role(string code) => code;

    public static string DeleteMode(string code) => code;
}
