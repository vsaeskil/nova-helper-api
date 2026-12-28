using System.Text.RegularExpressions;
using System.Globalization;
namespace Nova.Core;

public enum Feed { Demo, Manual, Discord }
public record Quote(int Standard, int? Bonus);
public record Publication(string Server, Feed Source, int Buyer, string Id, DateTimeOffset Time, Dictionary<string, Quote> Quotes, DateTimeOffset? Edited = null, string? Original = null);

// The original channel is not the personal server's destination channel.
public record Follow(string Destination, string SourceGuild, string SourceChannel, string Webhook)
{
    public bool Valid() => DiscordRoute.Snowflake(Destination) && DiscordRoute.Snowflake(SourceGuild)
        && DiscordRoute.Snowflake(SourceChannel) && Destination != SourceChannel && (Webhook == "" || DiscordRoute.Snowflake(Webhook));
}
public record DiscordRoute(string Guild = "", string Publisher = "", string One = "", string Two = "", string Three = "", string Food = "", bool Enabled = false)
{
    public bool NewsEnabled {get;init;}
    public string[] NewsChannels {get;init;}=["","","",""];
    public Follow[] NewsSources {get;init;}=[];
    public Follow[] Subscriptions { get; init; } = [];
    public DiscordRoute WithSource(Follow source, bool accept) => this with
    {
        Subscriptions = Subscriptions.Where(x => x.Destination != source.Destination).Concat(accept ? [source] : Array.Empty<Follow>()).ToArray()
    };
    public string[] Channels() => [One, Two, Three, Food];
    public static bool Snowflake(string? id) => id is { Length: >= 1 and <= 20 } && id[0] != '0' && id.All(char.IsAsciiDigit) && ulong.TryParse(id, out _);
    public bool Valid()
    {
        var ids = Channels().Where(x => x != "").ToArray();
        return NewsChannels is {Length:4} && (!NewsEnabled||Snowflake(Guild)&&NewsChannels.Any(x=>x!="")) && NewsChannels.All(x=>x==""||Snowflake(x)) &&
            NewsChannels.Where(x=>x!="").Distinct().Count()==NewsChannels.Count(x=>x!="") &&
            NewsSources!=null&&NewsSources.All(x=>x!=null&&x.Valid()&&NewsChannels.Contains(x.Destination)) &&
            NewsSources.DistinctBy(x=>x.Destination).Count()==NewsSources.Length &&
            Subscriptions != null && Subscriptions.All(x => x != null && x.Valid() && ids.Contains(x.Destination))
            && Subscriptions.Select(x => x.Destination).Distinct().Count() == Subscriptions.Length
            && new[] { Guild, Publisher, One, Two, Three, Food }.All(x => x == "" || Snowflake(x)) &&
            (!Enabled || (Guild != "" && Publisher != "" && ids.Length > 0));
    }
}

public static class PublicationParser
{
    static readonly Regex Line = new(@"^[^\p{L}\d$]*(?<name>" + string.Join("|", BuyerCatalog.Resources.Concat(BuyerCatalog.Food).Select(x => Regex.Escape(x.Name))) +
        @")\s*(?:[:：—–\-]+\s*)?\$?\s*(?<base>[0-9]{1,3}(?:[ ,\.][0-9]{3})+|[0-9]+)\s*\$?\s*(?:\(\s*\$?\s*(?<extra>[0-9]{1,3}(?:[ ,\.][0-9]{3})+|[0-9]+)\s*\$?\s*\))?\s*[.!;]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    static readonly Regex Header = new(
        @"^[^\p{L}\d]*(?:скупщик\s*(?:[—–:\-]\s*)?(?:(?:сырья|ресурсов|сырье|сырьё)\s*)?(?:[—–:\-]\s*)?(?:(?:№|#|номер|[nн](?:о|o|°|\.)?)\s*)?(?<number>\d+)(?!\d)(?:\s+(?:сырья|ресурсов))?|(?:скупщик\s+)?(?<food>продукт(?:ов|ы)|еды|продовольствия))(?=$|[\s:：.,!—–\-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    static readonly Regex ReversedHeader = new(
        @"^[^\p{L}\d]*(?:№|#|номер)?\s*(?<number>[123])(?:-?й)?[\s:.)—–\-]+скупщик\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    static Match Title(string line)
    {
        var match = Header.Match(line);
        return match.Success ? match : ReversedHeader.Match(line);
    }
    static string Clean(string line)
    {
        line = Regex.Replace(line, @"<a?:\w+:\d+>|:[A-Za-z0-9_]+:|[|*_~\x60\\\u200B-\u200F\u2060\uFEFF\uFE0F\u20E3]", "");
        return Regex.Replace(line, @"\s+", " ").Trim();
    }

    internal static bool HasPriceRow(string line)=>Line.IsMatch(Clean(line));
    static IEnumerable<string> Lines(string text)
    {
        foreach(string raw in text.Replace("\r\n","\n").Replace('\r','\n').Split('\n'))
        {
            var line=Clean(raw);
            if(line=="")continue;
            var title=Title(line);
            if(title.Success && title.Length<line.Length && Line.IsMatch(line[title.Length..]))
            {
                yield return title.Value;
                yield return line[title.Length..];
            }
            else yield return line;
        }
    }

    public static int? BuyerHint(string text)
    {
        foreach (string raw in text.Split('\n'))
        {
            var match = Title(Clean(raw));
            if (match.Success) return Buyer(match);
        }
        return null;
    }
    static int Buyer(Match m) => m.Groups["food"].Success ? 4 :
        m.Groups["number"].Value switch { "1" => 1, "2" => 2, "3" => 3, _ => 0 };

    public record Sections(Dictionary<int, Dictionary<string, Quote>> Items, int Conflicts, int Unassigned, int InvalidRows);
    public static Sections Split(string text, int[] slots, bool singleChannel)
    {
        if (text.Length > 40000) throw new InvalidDataException("Слишком длинная публикация.");
        var lines=Lines(text).ToArray();
        // Never let an unrecognised header leak rows into the previous buyer's prices.
        bool HasTitle(string line) => Regex.IsMatch(line, @"(?i)^[^\p{L}\d]*скупщик\b");
        bool named = lines.Any(x => Title(x).Success || HasTitle(x));
        int buyer = !named && slots.Length == 1 ? slots[0] : 0;
        var blocks = new Dictionary<int, List<string>>();
        int conflicts = 0, unassigned = 0, invalid = 0;
        foreach (var line in lines)
        {
            var m = Title(line);
            if (m.Success || HasTitle(line))
            {
                buyer = m.Success ? Buyer(m) : 0;
                if (buyer == 0 || (!singleChannel && !slots.Contains(buyer))) { buyer = 0; unassigned++; }
                continue;
            }
            if (buyer == 0) { if (!named && Line.IsMatch(line)) unassigned++; continue; }
            if (!blocks.TryGetValue(buyer, out var rows)) blocks[buyer] = rows = [];
            if (!Line.IsMatch(line) && line.Contains('$') && BuyerCatalog.Items(buyer == 4).Any(x => line.Contains(x.Name, StringComparison.OrdinalIgnoreCase))) invalid++;
            rows.Add(line);
        }
        var result = new Dictionary<int, Dictionary<string, Quote>>();
        foreach (var (id, linesForBuyer) in blocks)
        {
            try
            {
                var entries = Parse(string.Join("\n", linesForBuyer), id);
                if (entries.Count != 0) result[id] = entries;
            }
            catch (InvalidDataException) { conflicts++; }
        }
        return new(result, conflicts, unassigned, invalid);
    }

    static int Amount(string s)
    {
        if (!int.TryParse(new string(s.Where(char.IsAsciiDigit).ToArray()), NumberStyles.None, CultureInfo.InvariantCulture, out int result)
            || result is < 1 or > 999999999) throw new InvalidDataException("Проверьте диапазон цен.");
        return result;
    }
    public static Dictionary<string, Quote> Parse(string text, int buyer)
    {
        if (buyer is < 1 or > 4 || text.Length > 40000) throw new InvalidDataException("Неверный номер скупщика или размер текста.");
        var result = new Dictionary<string, Quote>();
        var items = BuyerCatalog.Items(buyer == 4);
        foreach (var raw in text.Split('\n'))
        {
            string line = Clean(raw);
            var m = Line.Match(line);
            if (!m.Success) continue;
            var product = items.SingleOrDefault(x => x.Name.Equals(m.Groups["name"].Value, StringComparison.OrdinalIgnoreCase));
            if (product == null) continue;
            int? extra = m.Groups["extra"].Success ? Amount(m.Groups["extra"].Value) : null;
            var quote = new Quote(Amount(m.Groups["base"].Value), extra);
            if (result.TryGetValue(product.Id, out var prior) && prior != quote)
                throw new InvalidDataException("Разные цены одного товара. Вставьте публикацию одного скупщика.");
            result[product.Id] = quote;
        }
        return result;
    }
    public static Publication Manual(string server, int buyer, string text, DateTimeOffset time)
    {
        var quotes = Parse(text, buyer);
        if (quotes.Count == 0) throw new InvalidDataException("Цен не найдено. Проверьте скупщика и формат сообщения.");
        var id = string.Join("|", quotes.OrderBy(x => x.Key).Select(x => $"{x.Key}:{x.Value.Standard}:{x.Value.Bonus}"));
        return new(server, Feed.Manual, buyer, id, time, quotes);
    }
}
