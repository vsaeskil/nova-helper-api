using System.Text.Json;
namespace Nova.Core;

// Independent of the stored follower route. Only a provisioned, approved bot may use this path.
public sealed record DirectNews(string Guild,string Channel,string[] Authors,bool Approved=false);

public sealed partial class DiscordClient
{
    public async Task<NewsBatch> ReadDirectNews(DirectNews source,string token,CancellationToken cancel)
    {
        if(!source.Approved || !DiscordRoute.Snowflake(source.Guild) || !DiscordRoute.Snowflake(source.Channel)
            || source.Authors is not {Length:>0} || !source.Authors.All(DiscordRoute.Snowflake)
            || string.IsNullOrWhiteSpace(token) || token.Any(char.IsWhiteSpace))
            throw new DiscordFailure("Не подтверждён прямой доступ к новостям.");
        var authors=source.Authors.ToHashSet(StringComparer.Ordinal);
        var me=await Get("users/@me",token,cancel);
        if(!me.TryGetProperty("bot",out var bot)||bot.ValueKind!=JsonValueKind.True)
            throw new DiscordFailure("Нужен официальный бот.");
        var path="channels/"+source.Channel;
        var meta=await Get(path,token,cancel);
        if(Str(meta,"id")!=source.Channel || Str(meta,"guild_id")!=source.Guild ||
           !meta.TryGetProperty("type",out var kind)||kind.ValueKind!=JsonValueKind.Number||
           !kind.TryGetInt32(out int type)||type is not (0 or 5))
            throw new DiscordFailure("Не совпадают параметры новостного канала.");
        var messages=await Get(path+"/messages?limit=100",token,cancel);
        if(messages.ValueKind!=JsonValueKind.Array)throw new DiscordFailure("История недоступна.");
        var batch=new NewsBatch([],new());
        var seen=new HashSet<string>();
        foreach(var m in messages.EnumerateArray())
        {
            batch.Status.Received++;
            if(m.ValueKind!=JsonValueKind.Object || Str(m,"channel_id")!=source.Channel ||
               m.TryGetProperty("guild_id",out _) && Str(m,"guild_id")!=source.Guild ||
               !m.TryGetProperty("author",out var author) || author.ValueKind!=JsonValueKind.Object ||
               !authors.Contains(Str(author,"id")) || !m.TryGetProperty("type",out var t) || t.GetRawText()!="0" ||
               m.TryGetProperty("webhook_id",out _) || m.TryGetProperty("message_reference",out _) ||
               m.TryGetProperty("message_snapshots",out _) ||
               m.TryGetProperty("flags",out var flags) && (flags.ValueKind!=JsonValueKind.Number ||
                   !flags.TryGetInt32(out var mask) || (mask & 10)!=0) ||
               !DateTimeOffset.TryParse(Str(m,"timestamp"),out var time))continue;
            var id=Str(m,"id");
            if(!DiscordRoute.Snowflake(id)||!seen.Add(id))continue;
            var key=source.Channel+"/"+id;
            var post=NewsPost.Extract(m,source.Channel,key,$"https://discord.com/channels/{source.Guild}/{key}",
                time,DateTimeOffset.TryParse(Str(m,"edited_timestamp"),out var edit)&&edit>time?edit:null);
            if(post==null){batch.Status.Empty++;continue;}
            batch.Items.Add(post);
            batch.Status.Recognized++;
        }
        return batch;
    }
}
