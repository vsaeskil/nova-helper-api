using Nova.Core;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

var opts=new JsonSerializerOptions(JsonSerializerDefaults.Web);
const string site="https://vsaeskil.github.io/nova-helper-api/";
using var web=CentralPrices.Transport();
web.MaxResponseContentBufferSize=32_000_000;
using var timer=new CancellationTokenSource(TimeSpan.FromMinutes(3));
var ct=timer.Token;
string Env(string name)=>Environment.GetEnvironmentVariable(name)?.Trim()??"";
string Clean(string input)=>Regex.Replace(Regex.Replace(input,@"<[@#][!&]?\d+>","[упоминание]"),
    @"https?://[^\s<>]+",m=>Safe(m.Value)?m.Value:"[ссылка в оригинале]");
bool Safe(string u)=>NewsPost.Web(u)&& !u.Contains('?') && !u.Contains("/webhooks/",StringComparison.OrdinalIgnoreCase);
try
{
    var old=await CentralPrices.Fetch(web,ct);
    var file="dist/prices.json";
    var pricesChanged=File.Exists(file);
    if(!pricesChanged && old==null)throw new InvalidDataException();
    if(pricesChanged)
    {
        var incoming=CentralPrices.Parse(File.ReadAllBytes(file));
        if(old!=null&&!incoming.NewerThan(old.PublishedAt,old.EditedAt))throw new InvalidDataException();
    }
    using var prev=await web.GetAsync(site+"news.json",ct);
    var fresh=prev.StatusCode==HttpStatusCode.NotFound && Env("NEWS_FIRST_RUN")=="true";
    if(!fresh)prev.EnsureSuccessStatusCode();
    var saved=fresh?null:await prev.Content.ReadAsByteArrayAsync(ct);
    var feed=saved==null?new FeedFile(1,[],new()):JsonSerializer.Deserialize<FeedFile>(saved,opts)!;
    if(feed.Schema!=1)throw new InvalidDataException();
    var all=feed.Posts.ToDictionary(p=>p.Key);
    bool changed=false;
    using var http=DiscordClient.Transport();
    var api=new DiscordClient(http);
    string guild=Env("NOVA_SOURCE_GUILD_ID");
    if(Env("NEWS_PUBLICATION_ALLOWED")=="true")
    foreach(var (name,tag,channelId) in new[]{("CHANGELOG","changes","1210533960371929098"),("RULES_NEWS","rules","1046521353475457044"),("HORIZON_NEWS","horizon","1562154626826895460")})
    {
        var dest=Env("DISCORD_"+name+"_CHANNEL_ID");
        var src=Env("NOVA_"+name.Replace("_NEWS","")+"_SOURCE_CHANNEL_ID");
        if(guild!="677478340164059137"||src!=channelId||!DiscordRoute.Snowflake(dest))
        {Console.WriteLine(tag+" invalid mapping");continue;}
        try
        {
            var route=new DiscordRoute(Env("DISCORD_GUILD_ID")){NewsEnabled=true,NewsChannels=[dest,"","",""],NewsSources=[new(dest,guild,src,"")]};
            var token=Env("DISCORD_BOT_TOKEN");
            var batch=Env("DIRECT_NEWS_APPROVED")=="true" && Env("DIRECT_"+name+"_AUTHORS")!=""
                ?await api.ReadDirectNews(new(guild,src,Env("DIRECT_"+name+"_AUTHORS").Split(','),true),token,ct)
                :await api.ReadNews(route,dest,token,ct);
            int accepted=0;
            foreach(var p in batch.Items)
            {
                if(!p.Key.StartsWith(src+"/")||!ulong.TryParse(p.Key.Split('/')[1],out var id))continue;
                var stamp=DateTimeOffset.FromUnixTimeMilliseconds((long)(id>>22)+1420070400000);
                if(stamp.Year<2020||stamp>DateTimeOffset.UtcNow.AddMinutes(2))continue;
                accepted++;
                if(all.TryGetValue(p.Key,out var existing)&&existing.Version>=(p.Edited??stamp))continue;
                if(Regex.IsMatch(p.Body,@"(?i)\b(?:test|тест|тестовая публикация)\b")&&p.Body.Trim().Length<50)continue;
                var links=new List<NewsLink>();
                foreach(var link in p.Links)
                {
                    if(link.Picture && NewsPost.Cdn(link.Url))
                    {
                        try
                        {
                            using var image=await web.GetAsync(link.Url,ct);
                            if(!image.IsSuccessStatusCode || image.Content.Headers.ContentType?.MediaType is not ("image/jpeg" or "image/png" or "image/webp" or "image/gif"))continue;
                            byte[] bytes=await image.Content.ReadAsByteArrayAsync(ct);
                            if(bytes.Length>4_000_000 || feed.Images.Values.Sum(x=>x.Length)+bytes.Length>18_000_000)continue;
                            string key=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                            feed.Images[key]=bytes;
                            links.Add(new("Изображение",key,true));
                        }
                        catch(HttpRequestException){}
                    }
                    else if(Safe(link.Url))links.Add(new(Clean(link.Label),link.Url));
                }
                var text=Clean(p.Body);
                if(text.Length==0&&links.Count==0)continue;
                all[p.Key]=p with{Destination=tag,At=stamp,Body=text,Links=links.ToArray()};
                changed=true;
            }
            Console.WriteLine($"{tag}: received {batch.Status.Received}, verified {accepted}");
        }
        catch(DiscordFailure ex){Console.WriteLine($"{tag}: Discord HTTP {ex.Status}");}
        catch(Exception){Console.WriteLine(tag+" unavailable");}
    }
    if(fresh)changed=true;
    if(!changed&&!pricesChanged)return 0;
    var posts=all.Values.GroupBy(p=>p.Destination).SelectMany(g=>g.OrderByDescending(p=>p.At).Take(100)).ToArray();
    var used=posts.SelectMany(p=>p.Links).Where(x=>x.Picture).Select(x=>x.Url).ToHashSet();
    var output=changed?JsonSerializer.SerializeToUtf8Bytes(new FeedFile(1,posts,feed.Images.Where(x=>used.Contains(x.Key)).ToDictionary()),opts):saved!;
    if(output.Length>31_000_000)throw new InvalidDataException();
    Directory.CreateDirectory("dist");
    if(!pricesChanged)File.WriteAllBytes(file,old!.Encode());
    File.WriteAllBytes("dist/news.json",output);
    Console.WriteLine($"Ready: 52 prices and {posts.Length} posts.");
    return 0;
}
catch(Exception){Console.Error.WriteLine("Snapshot unavailable. Deployment cancelled.");return 1;}
record FeedFile(int Schema,NewsPost[] Posts,Dictionary<string,byte[]> Images);
