using System.Text.Json;
using System.Text.RegularExpressions;
using System.Globalization;
namespace Nova.Core;

public record NewsLink(string Label,string Url,bool Picture=false);
public record NewsPost(string Destination,string Key,string Original,DateTimeOffset At,DateTimeOffset? Edited,
    string Body,NewsLink[] Links,bool Read=false)
{
    public DateTimeOffset Version=>Edited??At;
    public static readonly string[] Names=["Лог изменений","Редакция правил","Новости проекта","Новости Horizon"];
    public static bool Web(string url)=>url.Length<2048&&Uri.TryCreate(url,UriKind.Absolute,out var u)&&
        u.Scheme==Uri.UriSchemeHttps&&u.UserInfo==""&&u.Host!=""&&!url.Contains('\\')&&!url.Any(char.IsControl);
    public static bool Cdn(string url)=>Web(url)&&new Uri(url).Host is "cdn.discordapp.com" or "media.discordapp.net";
    internal static NewsPost? FromMessage(JsonElement m,Follow source,string id,string original,DateTimeOffset at,DateTimeOffset? edit)
        => Extract(m,source.Destination,original==""?source.Destination+"/"+id:source.SourceChannel+"/"+original,
            new FollowCandidate(source,original).Link,at,edit);
    internal static NewsPost? Extract(JsonElement m,string destination,string key,string address,DateTimeOffset at,DateTimeOffset? edit)
    {
        static string Str(JsonElement item,string key)=>item.ValueKind==JsonValueKind.Object&&item.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!:"";
        static IEnumerable<JsonElement> ArrayOf(JsonElement item,string key)=>item.ValueKind==JsonValueKind.Object&&item.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.Array?v.EnumerateArray():[];
        var links=new List<NewsLink>();
        void Link(string url,string label="",bool image=false)
        {
            if(!Web(url)||links.Any(x=>x.Url==url)||links.Count>=40)return;
            links.Add(new(label==""?new Uri(url).Host:label,url,image&&Cdn(url)));
        }
        var lines=new List<string>{Str(m,"content")};
        foreach(var embed in ArrayOf(m,"embeds"))
        {
            if(embed.ValueKind!=JsonValueKind.Object)continue;
            if(embed.TryGetProperty("author",out var a))lines.Add(Str(a,"name"));
            lines.Add(Str(embed,"title"));lines.Add(Str(embed,"description"));
            Link(Str(embed,"url"),Str(embed,"title"));
            foreach(var field in ArrayOf(embed,"fields")){lines.Add(Str(field,"name"));lines.Add(Str(field,"value"));}
            foreach(var picture in new[]{"image","thumbnail"})
                if(embed.TryGetProperty(picture,out var image))
                    Link(Cdn(Str(image,"proxy_url"))?Str(image,"proxy_url"):Str(image,"url"),"Изображение",true);
            if(embed.TryGetProperty("footer",out var footer))lines.Add(Str(footer,"text"));
        }
        foreach(var file in ArrayOf(m,"attachments"))
            Link(Str(file,"url"),Str(file,"filename"),Str(file,"content_type").StartsWith("image/"));
        string body=string.Join("\n",lines.Where(x=>!string.IsNullOrWhiteSpace(x))).Trim();
        if(body.Length>40000)return null;
        foreach(Match match in Regex.Matches(body,@"https://[^\s<>""\]\)]+")) Link(match.Value.TrimEnd('.',',','!'));
        if(body==""&&links.Count==0)return null;
        return new(destination,key,address,at,edit,body,links.ToArray());
    }
}

public record NewsBatch(List<NewsPost> Items,SyncBatch Status);
public sealed partial class DiscordClient
{
    public async Task<NewsBatch> ReadNews(DiscordRoute route,string channel,string token,CancellationToken ct)
    {
        if(!route.Valid()||!route.NewsEnabled||!DiscordRoute.Snowflake(route.Guild)||!DiscordRoute.Snowflake(channel)||!route.NewsChannels.Contains(channel)||
           string.IsNullOrWhiteSpace(token)||token.Any(char.IsWhiteSpace))throw new DiscordFailure("Проверьте канал новостей и настройки бота.");
        var meta=await Get("channels/"+channel,token,ct);
        if(Str(meta,"id")!=channel||Str(meta,"guild_id")!=route.Guild)throw new DiscordFailure("Канал новостей не принадлежит серверу.");
        var messages=await Get($"channels/{channel}/messages?limit=100",token,ct);
        if(messages.ValueKind!=JsonValueKind.Array)throw new DiscordFailure("Не удалось открыть историю новостей.");
        var batch=new NewsBatch([],new());
        var sources=new Dictionary<string,string>();
        var lookup=Verifier(route.Guild,channel,token,ct);
        var newsRoute=route with {Subscriptions=route.NewsSources};
        foreach(var m in messages.EnumerateArray())DiscordMessages.CollectFollow(m,route.Guild,channel,sources);
        foreach(var m in messages.EnumerateArray())
            await DiscordMessages.Read(m,"",newsRoute,channel,[],false,batch.Status,sources,lookup,batch.Items);
        return batch;
    }
}
