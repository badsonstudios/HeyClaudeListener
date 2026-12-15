using System.Globalization;
using System.Text;

namespace HeyClaudeListener.Wake;

/// <summary>
/// Turns a typed phrase ("Hey Claude") into the sherpa-onnx keyword line the KWS model expects,
/// e.g. "▁HE Y ▁CL A U DE :1.5 #0.25 @HEY_CLAUDE". Uses the model's own bpe.model, so any phrase works with no training.
/// </summary>
/// <remarks>
/// The gigaspeech KWS "bpe.model" is a SentencePiece <b>unigram</b> model (icefall default). Microsoft.ML.Tokenizers
/// fails to load it (its special pieces are &lt;blk&gt;/&lt;sos/eos&gt;/&lt;unk&gt;), so this reads the pieces and scores
/// straight from the protobuf and does SentencePiece's Viterbi segmentation, one whitespace-separated word at a time
/// (split_by_whitespace), which is what sherpa-onnx's text2token produces.
/// </remarks>
public sealed class PhraseTokenizer
{
    public const char Space = '▁'; // ▁

    private readonly Dictionary<string, float> _pieces = new(StringComparer.Ordinal);
    private readonly HashSet<string> _vocab;
    private readonly int _maxPieceLen;

    public PhraseTokenizer(string bpeModelPath, string tokensPath)
    {
        foreach (var (piece, score, type) in ReadPieces(File.ReadAllBytes(bpeModelPath)))
        {
            if (type is 1 or 4) // NORMAL, USER_DEFINED
                _pieces[piece] = score;
        }
        if (_pieces.Count == 0) throw new InvalidDataException("bpe.model has no pieces.");
        _maxPieceLen = _pieces.Keys.Max(p => p.Length);

        _vocab = File.ReadLines(tokensPath, Encoding.UTF8)
            .Select(l => l.Split(' ', 2)[0])
            .Where(t => t.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>"Hey, Claude!" → "HEY CLAUDE": upper case, letters/digits/apostrophes only, single spaces.</summary>
    public static string Normalize(string phrase)
    {
        var sb = new StringBuilder();
        foreach (char c in phrase.ToUpperInvariant())
        {
            if (char.IsLetterOrDigit(c) || c == '\'') sb.Append(c);
            else sb.Append(' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Model tokens for a phrase. Throws if part of it can't be represented.</summary>
    public IReadOnlyList<string> Tokens(string phrase)
    {
        string text = Normalize(phrase);
        if (text.Length == 0) throw new ArgumentException("The phrase has no letters in it.");

        var tokens = new List<string>();
        foreach (var word in text.Split(' '))
        {
            var seg = Viterbi(Space + word)
                      ?? throw new ArgumentException($"The model can't spell \"{word}\".");
            tokens.AddRange(seg);
        }

        var missing = tokens.Where(t => !_vocab.Contains(t)).ToList();
        if (missing.Count > 0)
            throw new ArgumentException($"The model can't represent part of \"{phrase}\" ({string.Join(", ", missing)}).");
        return tokens;
    }

    /// <summary>Full keyword line for sherpa-onnx: tokens, boost, threshold, display name.</summary>
    public string KeywordLine(string phrase, double boost, double threshold) =>
        KeywordLines(phrase, boost, threshold, maxLines: 1)[0];

    /// <summary>
    /// Keyword lines for the best few ways of spelling the phrase in model pieces, all with the same display name.
    /// Words the model has no single piece for (e.g. "TRON" → ▁T RO N / ▁T R ON) can come out of the acoustic
    /// model as a non-canonical split, so listing alternatives makes uncommon words much easier to hear.
    /// </summary>
    public IReadOnlyList<string> KeywordLines(string phrase, double boost, double threshold, int maxLines = 4)
    {
        string text = Normalize(phrase);
        if (text.Length == 0) throw new ArgumentException("The phrase has no letters in it.");
        _ = Tokens(phrase); // validates the canonical spelling

        // Per word: its top segmentations with scores. Then combine words, best total first.
        var perWord = text.Split(' ').Select(w => TopSegmentations(Space + w, 3)).ToList();
        var combos = new List<(double Score, List<string> Tokens)> { (0, new List<string>()) };
        foreach (var options in perWord)
        {
            combos = combos.SelectMany(c => options.Select(o => (c.Score + o.Score, c.Tokens.Concat(o.Tokens).ToList())))
                           .OrderByDescending(c => c.Item1)
                           .Take(maxLines)
                           .ToList();
        }

        string display = text.Replace(' ', '_');
        string suffix = string.Create(CultureInfo.InvariantCulture, $" :{boost:0.###} #{threshold:0.###} @{display}");
        return combos.Where(c => c.Tokens.All(_vocab.Contains))
                     .Select(c => string.Join(' ', c.Tokens) + suffix)
                     .Distinct()
                     .ToList();
    }

    /// <summary>The <paramref name="k"/> highest-scoring splits of a word (exhaustive; words are short).</summary>
    private List<(double Score, List<string> Tokens)> TopSegmentations(string s, int k)
    {
        // best[i] = top-k (score, tokens) for prefix s[..i]
        var best = new List<(double Score, List<string> Tokens)>[s.Length + 1];
        best[0] = [(0, [])];
        for (int end = 1; end <= s.Length; end++)
        {
            var cands = new List<(double, List<string>)>();
            for (int len = 1; len <= Math.Min(_maxPieceLen, end); len++)
            {
                int start = end - len;
                if (best[start] is not { Count: > 0 } prev) continue;
                string piece = s.Substring(start, len);
                if (!_pieces.TryGetValue(piece, out float score)) continue;
                foreach (var (ps, pt) in prev) cands.Add((ps + score, [.. pt, piece]));
            }
            best[end] = cands.OrderByDescending(c => c.Item1).Take(k).ToList();
        }
        return best[s.Length] ?? [];
    }

    /// <summary>Highest-scoring split of <paramref name="s"/> into known pieces, or null if impossible.</summary>
    private List<string>? Viterbi(string s)
    {
        int n = s.Length;
        var best = new double[n + 1];
        var from = new int[n + 1];
        Array.Fill(best, double.NegativeInfinity);
        best[0] = 0;

        for (int end = 1; end <= n; end++)
        {
            for (int len = 1; len <= Math.Min(_maxPieceLen, end); len++)
            {
                int start = end - len;
                if (double.IsNegativeInfinity(best[start])) continue;
                if (!_pieces.TryGetValue(s.Substring(start, len), out float score)) continue;
                double cand = best[start] + score;
                if (cand > best[end]) { best[end] = cand; from[end] = start; }
            }
        }

        if (double.IsNegativeInfinity(best[n])) return null;
        var result = new List<string>();
        for (int end = n; end > 0; end = from[end]) result.Add(s[from[end]..end]);
        result.Reverse();
        return result;
    }

    /// <summary>Minimal protobuf reader for ModelProto.pieces (field 1): piece (1, string), score (2, float), type (3, enum).</summary>
    internal static IEnumerable<(string Piece, float Score, int Type)> ReadPieces(byte[] data)
    {
        int pos = 0;
        while (pos < data.Length)
        {
            ulong key = ReadVarint(data, ref pos);
            int field = (int)(key >> 3), wire = (int)(key & 7);
            if (field == 1 && wire == 2)
            {
                int len = (int)ReadVarint(data, ref pos);
                yield return ReadPiece(data, pos, pos + len);
                pos += len;
            }
            else Skip(data, ref pos, wire);
        }
    }

    private static (string, float, int) ReadPiece(byte[] data, int pos, int end)
    {
        string piece = "";
        float score = 0;
        int type = 1; // NORMAL is the proto default
        while (pos < end)
        {
            ulong key = ReadVarint(data, ref pos);
            int field = (int)(key >> 3), wire = (int)(key & 7);
            switch (field, wire)
            {
                case (1, 2):
                    int len = (int)ReadVarint(data, ref pos);
                    piece = Encoding.UTF8.GetString(data, pos, len);
                    pos += len;
                    break;
                case (2, 5):
                    score = BitConverter.ToSingle(data, pos);
                    pos += 4;
                    break;
                case (3, 0):
                    type = (int)ReadVarint(data, ref pos);
                    break;
                default:
                    Skip(data, ref pos, wire);
                    break;
            }
        }
        return (piece, score, type);
    }

    private static ulong ReadVarint(byte[] data, ref int pos)
    {
        ulong result = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            byte b = data[pos++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
        }
        throw new InvalidDataException("Bad varint in bpe.model.");
    }

    private static void Skip(byte[] data, ref int pos, int wire)
    {
        switch (wire)
        {
            case 0: ReadVarint(data, ref pos); break;
            case 1: pos += 8; break;
            case 2:
                int len = (int)ReadVarint(data, ref pos); // separate statement: "pos += Read(ref pos)" reads pos first
                pos += len;
                break;
            case 5: pos += 4; break;
            default: throw new InvalidDataException($"Unsupported protobuf wire type {wire} in bpe.model at byte {pos} of {data.Length}.");
        }
    }
}
