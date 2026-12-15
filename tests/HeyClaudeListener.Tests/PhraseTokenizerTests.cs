using System.Text;
using HeyClaudeListener.Wake;

namespace HeyClaudeListener.Tests;

/// <summary>
/// Checks the C# tokenizer against keywords.txt shipped with the sherpa-onnx model, which was produced by
/// sherpa-onnx's own text2token. Skipped (passes trivially) if tools\get-models.ps1 hasn't been run.
/// </summary>
public class PhraseTokenizerTests
{
    private static readonly string KwsDir = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "src", "HeyClaudeListener", "models", "kws"));

    private static PhraseTokenizer? Load() =>
        File.Exists(Path.Combine(KwsDir, "bpe.model"))
            ? new PhraseTokenizer(Path.Combine(KwsDir, "bpe.model"), Path.Combine(KwsDir, "tokens.txt"))
            : null;

    [Fact]
    public void Matches_sherpa_text2token_reference()
    {
        var tok = Load();
        if (tok is null) return;

        var reference = File.ReadAllLines(Path.Combine(KwsDir, "keywords.txt"), Encoding.UTF8)
            .Where(l => l.Trim().Length > 0)
            .ToList();
        Assert.NotEmpty(reference);

        foreach (var line in reference)
        {
            // Rebuild the words from the tokens, then tokenize them again in C#.
            string expected = line.Trim();
            string words = expected.Replace(" ", "").Replace('▁', ' ').Trim();
            string actual = string.Join(' ', tok.Tokens(words));
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void Builds_keyword_line()
    {
        var tok = Load();
        if (tok is null) return;

        string line = tok.KeywordLine("Hey, Claude!", 1.5, 0.25);
        Assert.StartsWith("▁HE Y ", line);
        Assert.EndsWith(" :1.5 #0.25 @HEY_CLAUDE", line);
    }

    [Fact]
    public void Hey_Tron_tokenizes_and_validates()
    {
        var (errors, warnings) = PhraseValidator.Check(["Hey Tron"]);
        Assert.Empty(errors);
        Assert.Empty(warnings);

        var tok = Load();
        if (tok is null) return;
        var tokens = tok.Tokens("Hey Tron");
        Assert.Equal("▁HE", tokens[0]);
        Assert.Equal("HEYTRON", string.Concat(tokens).Replace("▁", ""));
    }

    [Theory]
    [InlineData("Tron", true)]
    [InlineData("hey there", false)]
    [InlineData("one two three four five six", true)]
    [InlineData("", true)]
    public void Validator_errors(string phrase, bool hasError) =>
        Assert.Equal(hasError, PhraseValidator.Check([phrase]).Errors.Count > 0);

    [Fact]
    public void Validator_warns_on_everyday_words()
    {
        var (errors, warnings) = PhraseValidator.Check(["okay yes"]);
        Assert.Empty(errors);
        Assert.NotEmpty(warnings);
    }

    [Theory]
    [InlineData("hey claude", "HEY CLAUDE")]
    [InlineData("  Hey,   Claude!! ", "HEY CLAUDE")]
    [InlineData("okay computer's on", "OKAY COMPUTER'S ON")]
    public void Normalizes(string input, string expected) =>
        Assert.Equal(expected, PhraseTokenizer.Normalize(input));
}
