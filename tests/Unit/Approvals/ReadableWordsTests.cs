using System.Text.Json;
using System.Text.RegularExpressions;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Approvals;

/// <summary>What a person reads in an approval request is written in words, never with the codes of the catalogs.</summary>
public partial class ReadableWordsTests
{
    private static readonly string[] Roles = ["user", "admin", "superadmin"];

    private static readonly string[] DeleteModes = ["keep", "propagate"];

    /// <summary>The words of <c>action-labels.ts</c> of the PWA.</summary>
    [Theory]
    [InlineData("read", "Leer")]
    [InlineData("write", "Escribir")]
    [InlineData("delete", "Borrar")]
    [InlineData("restore", "Restaurar")]
    [InlineData("move", "Mover")]
    [InlineData("history", "Ver el historial")]
    [InlineData("share", "Compartir")]
    [InlineData("admin", "Administrar")]
    [InlineData("backup.manage", "Gestionar copias")]
    [InlineData("token.issue", "Emitir tokens")]
    public void An_action_has_the_word_of_the_PWA(string code, string word) => Assert.Equal(word, ReadableWords.Action(code));

    [Theory]
    [InlineData("user", "Usuario")]
    [InlineData("admin", "Administrador")]
    [InlineData("superadmin", "Superadministrador")]
    public void A_role_has_the_word_of_the_PWA(string code, string word) => Assert.Equal(word, ReadableWords.Role(code));

    [Theory]
    [InlineData("keep", "se conservan")]
    [InlineData("propagate", "se propagan")]
    public void A_delete_mode_is_written_in_words(string code, string word) => Assert.Equal(word, ReadableWords.DeleteMode(code));

    [Fact]
    public void Every_action_of_the_catalog_has_a_word() =>
        Assert.All(NodeActions.All, code => Assert.NotEqual(code, ReadableWords.Action(code)));

    /// <summary>
    /// The summary, the details and the warnings of every shape. Names and paths go between angle quotes and are left out,
    /// and so is the text of the AI, which the server does not write.
    /// </summary>
    [Fact]
    public void No_text_for_people_in_the_shapes_has_a_code_of_a_catalog()
    {
        string[] codes = [.. NodeActions.All, .. Roles, .. DeleteModes];
        var code = new Regex($@"(?<![\w.])({string.Join('|', codes.Select(Regex.Escape))})(?![\w]|\.\w)");

        var found = new List<string>();
        using var shapes = JsonDocument.Parse(File.ReadAllText(ShapesFile()));
        foreach (var shape in shapes.RootElement.GetProperty("cases").EnumerateArray())
        {
            var view = shape.GetProperty("view");
            var texts = new List<string> { shape.GetProperty("summary").GetString()! };
            if (view.TryGetProperty("details", out var details))
                texts.AddRange(details.EnumerateArray().SelectMany(d => new[] { d.GetProperty("label").GetString()!, d.GetProperty("value").GetString()! }));
            if (view.TryGetProperty("warnings", out var warnings))
                texts.AddRange(warnings.EnumerateArray().Select(w => w.GetString()!));

            found.AddRange(texts.Where(t => code.IsMatch(Quoted().Replace(t, "«»")))
                .Select(t => $"{shape.GetProperty("name").GetString()}: {t}"));
        }

        Assert.True(found.Count == 0, "Codes in texts for people:\n" + string.Join('\n', found));
    }

    private static string ShapesFile()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "DeviceCloud.slnx")))
            directory = directory.Parent!;
        return Path.Combine(directory.FullName, "tests/Unit/Approvals/approval-shapes.json");
    }

    [GeneratedRegex("«[^«»]*»")]
    private static partial Regex Quoted();
}
