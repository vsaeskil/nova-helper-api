using Nova.Core;

if(args is ["--self-test"]) { await Checks.Run(); return 0; }
try
{
    string Required(string name) => Environment.GetEnvironmentVariable(name)?.Trim() is {Length:>0} s
        ? s : throw new InvalidOperationException();
    if(Required("PRICES_PUBLICATION_ALLOWED")!="true")throw new InvalidOperationException();
    var channel=Required("DISCORD_CHANNEL_ID");
    var pin=new Follow(channel,Required("NOVA_SOURCE_GUILD_ID"),Required("NOVA_SOURCE_CHANNEL_ID"),
        Environment.GetEnvironmentVariable("NOVA_WEBHOOK_ID")?.Trim()??"");
    var route=new DiscordRoute(Required("DISCORD_GUILD_ID"),"1488847809816952832",
        channel,channel,channel,channel,true){Subscriptions=[pin]};
    using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
    using var discord=DiscordClient.Transport();
    var batch=await new DiscordClient(discord).Read("central",route,Required("DISCORD_BOT_TOKEN"),false,timeout.Token);
    var next=Snapshot.Latest(batch.Posts);
    var selected=batch.Posts.First(p=>p.Time==next.PublishedAt && p.Edited==next.EditedAt &&
        batch.AuditReports.ContainsKey(p.Id));
    Console.WriteLine(batch.AuditReports[selected.Id]);
    using var pages=CentralPrices.Transport();
    var old=await CentralPrices.Fetch(pages,timeout.Token);
    if(old==null && Environment.GetEnvironmentVariable("BOOTSTRAP")!="true")
    {
        Console.Error.WriteLine("Pages: 404. First deployment requires manual bootstrap.");
        return 1;
    }
    if(old!=null && !next.NewerThan(old.PublishedAt,old.EditedAt))
    {
        if(old.Encode().SequenceEqual(next.Encode()))Console.WriteLine("Pages matches the selected Discord snapshot.");
        Console.WriteLine("No newer complete publication.");
        return 0;
    }
    Directory.CreateDirectory("dist");
    File.WriteAllBytes("dist/prices.json",next.Encode());
    Console.WriteLine($"52 prices, published {next.PublishedAt:O}");
    return 0;
}
catch(Exception e)
{
    Console.Error.WriteLine(e switch {
        DiscordFailure f => $"Discord API or route failure (HTTP {f.Status}).",
        InvalidOperationException => "Check repository variables and secret.",
        InvalidDataException => "Incomplete or invalid prices. Check source pin, message access and previous JSON.",
        _ => "Synchronization failed. Previous deployment retained."
    });
    return 1;
}

internal static class Snapshot
{
    internal static CentralPrices Latest(IEnumerable<Publication> posts)
    {
        foreach(var group in posts.Where(x=>x.Source==Feed.Discord).GroupBy(x=>x.Id)
            .OrderByDescending(g=>g.First().Time).ThenByDescending(g=>g.First().Edited))
        {
            var first=group.First();
            if(group.Count()!=4 || group.Select(x=>x.Buyer).Distinct().Count()!=4 ||
                group.Any(x=>x.Time!=first.Time || x.Edited!=first.Edited || x.Buyer is <1 or >4 ||
                    x.Quotes.Count!=BuyerCatalog.Items(x.Buyer==4).Length))continue;
            var rows=new List<CentralRow>();
            foreach(var post in group.OrderBy(x=>x.Buyer))
                foreach(var item in BuyerCatalog.Items(post.Buyer==4))
                    if(post.Quotes.TryGetValue(item.Id,out var q))
                        rows.Add(new(post.Buyer,item.Id,item.Name,q.Standard,q.Bonus));
            try { return new CentralPrices(1,first.Time.ToUniversalTime(),first.Edited?.ToUniversalTime(),rows.ToArray()).Validate(); }
            catch(InvalidDataException){ /* try the previous complete message, never combine posts */ }
        }
        throw new InvalidDataException();
    }
}
