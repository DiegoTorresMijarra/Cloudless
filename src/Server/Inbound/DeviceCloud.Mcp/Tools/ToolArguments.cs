using System.ComponentModel;
using System.Text.Json.Serialization;

namespace DeviceCloud.Mcp.Tools;

[JsonConverter(typeof(JsonStringEnumConverter<ContentEncoding>))]
public enum ContentEncoding
{
    [JsonStringEnumMemberName("utf8")] Utf8,
    [JsonStringEnumMemberName("base64")] Base64,
}

[JsonConverter(typeof(JsonStringEnumConverter<WriteConflictBehavior>))]
public enum WriteConflictBehavior
{
    [JsonStringEnumMemberName("fail")] Fail,
    [JsonStringEnumMemberName("new_version")] NewVersion,
    [JsonStringEnumMemberName("keep_both")] KeepBoth,
}

[JsonConverter(typeof(JsonStringEnumConverter<IssuedTokenKind>))]
public enum IssuedTokenKind
{
    [JsonStringEnumMemberName("ai")] Ai,
    [JsonStringEnumMemberName("api_key")] ApiKey,
}

[JsonConverter(typeof(JsonStringEnumConverter<UserOperation>))]
public enum UserOperation
{
    [JsonStringEnumMemberName("create")] Create,
    [JsonStringEnumMemberName("deactivate")] Deactivate,
    [JsonStringEnumMemberName("reactivate")] Reactivate,
    [JsonStringEnumMemberName("unlock")] Unlock,
    [JsonStringEnumMemberName("update_profile")] UpdateProfile,
}

[JsonConverter(typeof(JsonStringEnumConverter<AclPrincipalType>))]
public enum AclPrincipalType
{
    [JsonStringEnumMemberName("user")] User,
    [JsonStringEnumMemberName("group")] Group,
}

public sealed record AclPrincipalArgument(AclPrincipalType Type, string Name);

// The shapes of POST /api/backup/jobs; the adapter does not share types with the REST one.
public sealed record BackupFiltersArgument(
    IReadOnlyList<string>? Include = null,
    IReadOnlyList<string>? Exclude = null,
    long? MaxFileSizeBytes = null,
    bool ExcludeHidden = false);

public sealed record BackupSourceArgument(string Name, [property: Description("Ruta en el Dispositivo.")] string ClientPath, BackupFiltersArgument? Filters = null);

public sealed record BackupScheduleArgument(
    string Kind,
    int? IntervalMinutes = null,
    string? Cron = null,
    string? TimeZone = null,
    bool WifiOnly = false,
    bool ChargingOnly = false);
