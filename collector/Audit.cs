using Nova.Core;
using System.Text.RegularExpressions;

// Separate literal cross-check. Never output message content or channel metadata.
internal static class Audit
{
    internal static string Compare(CentralPrices snapshot,string body,bool referenced)
    {
        int buyer=0;
        var matched=new HashSet<(int,string)>();
        foreach(string raw in body.Split('\n'))
        {
            string line=Regex.Replace(raw,@"<[^>]+>|[*_`~|\\\u200B-\u200F\uFEFF\uFE0F]","",RegexOptions.None,TimeSpan.FromMilliseconds(100));
            line=Regex.Replace(line,@"\s+"," ").Trim();
            var header=Regex.Match(line,@"(?i)скупщик\s+(?:сырья\s*(?:№|#)?\s*([123])|продуктов)");
            if(header.Success){buyer=header.Groups[1].Success?int.Parse(header.Groups[1].Value):4;continue;}
            if(buyer==0)continue;
            foreach(var row in snapshot.Prices.Where(x=>x.Buyer==buyer))
            {
                var idx=line.IndexOf(row.Name,StringComparison.OrdinalIgnoreCase);
                if(idx<0)continue;
                var tail=line[(idx+row.Name.Length)..];
                var values=Regex.Matches(tail,@"[0-9]+").Select(x=>x.Value).ToArray();
                string[] expected=row.Bonus is int b?[row.Normal.ToString(),b.ToString()]:[row.Normal.ToString()];
                if(values.SequenceEqual(expected))matched.Add((buyer,row.Id));
            }
        }
        var msk=snapshot.PublishedAt.ToOffset(TimeSpan.FromHours(3)).ToString("dd.MM.yyyy HH:mm",System.Globalization.CultureInfo.InvariantCulture);
        return $"Source comparison: {matched.Count}/52 literal rows; original reference: {referenced}; MSK header match: {body.Contains(msk)}";
    }
}
