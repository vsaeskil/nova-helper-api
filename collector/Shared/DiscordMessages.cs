using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nova.Core;

public record FollowCandidate(Follow Source, string Message)
{
    public string Link => $"https://discord.com/channels/{Source.SourceGuild}/{Source.SourceChannel}"+(Message==""?"":"/"+Message);
}

internal record HookLookup(Follow? Source, string Reason);
public sealed class SyncBatch
{
    internal Dictionary<string, string> AuditReports { get; } = [];
    public List<Publication> Posts { get; } = [];
    public List<FollowCandidate> Candidates { get; } = [];
    public Dictionary<string, int> Reasons { get; } = new();
    public List<string> Diagnostics {get;}=[];
    public int Received { get; internal set; }
    public int Recognized { get; internal set; }
    public int Empty { get; internal set; }
    public int Ignored => Received - Recognized - Empty;
    public int Prices => Posts.Sum(p => p.Quotes.Count);
    public int Bonuses => Posts.Sum(p => p.Quotes.Values.Count(q => q.Bonus.HasValue));
    public int ViaFollow { get; internal set; }
    public int DetectedFollows {get;internal set;}
    public int Pending {get;internal set;}
    public bool Limited { get; internal set; }
    internal void Note(string reason, int n = 1)
    {
        if (n > 0) Reasons[reason] = Reasons.GetValueOrDefault(reason) + n;
    }
    public string Details()
    {
        string summary = $"Получено сообщений · {Received}   Публикаций с ценами · {Recognized}   Из них по подписке · {ViaFollow}\n"
            +$"Обнаружено сообщений подписки · {DetectedFollows}   Ждут подтверждения · {Pending}\n"
            + $"Разделов · {Posts.Count}   Цен · {Prices} обычных и {Bonuses} бонусных   Пропущено сообщений · {Ignored + Empty}";
        return summary + string.Concat(Reasons.Select(k => "\n• " + k.Key + " · " + k.Value)) +
            (Limited ? "\nДостигнут предел просмотра истории." : "");
    }
}

internal static class DiscordMessages
{
    const int Crosspost=1<<1, Deleted=1<<3;
    static bool Obj(JsonElement o,string key,out JsonElement v)
    {
        v=default;
        return o.ValueKind==JsonValueKind.Object && o.TryGetProperty(key,out v) && v.ValueKind==JsonValueKind.Object;
    }
    static string Str(JsonElement o,string key) =>
        o.ValueKind==JsonValueKind.Object&&o.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!:"";
    static int Number(JsonElement o,string key) =>
        o.ValueKind!=JsonValueKind.Object||!o.TryGetProperty(key,out var v)||v.ValueKind==JsonValueKind.Null?0:
        v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out int n)?n:-1;
    static IEnumerable<JsonElement> ArrayOf(JsonElement o,string name) =>
        o.ValueKind==JsonValueKind.Object&&o.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.Array?v.EnumerateArray():[];
    static bool ValidId(string id)=>DiscordRoute.Snowflake(id);
    static bool Present(JsonElement o,string key)=>o.ValueKind==JsonValueKind.Object && o.TryGetProperty(key,out var v)&&v.ValueKind!=JsonValueKind.Null;

    internal static Follow? Webhook(JsonElement hook,string guild,string channel,string id)
    {
        if(Number(hook,"type")!=2 || Str(hook,"id")!=id || Str(hook,"guild_id")!=guild || Str(hook,"channel_id")!=channel ||
            !Obj(hook,"source_guild",out var g)||!Obj(hook,"source_channel",out var c))return null;
        var source=new Follow(channel,Str(g,"id"),Str(c,"id"),id);
        return source.Valid()?source:null;
    }

    // A type 12 event only supplies the mapping between the original channel and its guild.
    // It never authorizes other messages or identifies an arbitrary webhook as a follower.
    internal static void CollectFollow(JsonElement m,string guild,string channel,Dictionary<string,string> sources)
    {
        if(Number(m,"type")!=12 || Str(m,"channel_id")!=channel || (Str(m,"guild_id") is {Length:>0} actual && actual!=guild)
           || Present(m,"webhook_id") || !Obj(m,"message_reference",out var r) || Number(r,"type")!=0)return;
        var c=Str(r,"channel_id");var g=Str(r,"guild_id");
        if(ValidId(c)&&ValidId(g)&&c!=channel)sources[c]=sources.TryGetValue(c,out var prior)&&prior!=g?"":g;
    }

    static void AddComponents(JsonElement o,List<string> lines,int depth=0)
    {
        if(depth>5)return;
        foreach(var part in ArrayOf(o,"components"))
        {
            if(Number(part,"type")==10)lines.Add(Str(part,"content"));
            AddComponents(part,lines,depth+1);
        }
    }

    static string Body(JsonElement m)
    {
        var lines=new List<string>{Str(m,"content")};
        foreach(var embed in ArrayOf(m,"embeds"))
        {
            if(Obj(embed,"author",out var owner))lines.Add(Str(owner,"name"));
            lines.Add(Str(embed,"title"));
            lines.Add(Str(embed,"description"));
            foreach(var field in ArrayOf(embed,"fields"))
            {
                string name=Str(field,"name").Trim(),value=Str(field,"value").Trim();
                if(PublicationParser.BuyerHint(name)!=null || value.Contains('\n') || PublicationParser.BuyerHint(value)!=null ||
                    PublicationParser.HasPriceRow(value))
                { lines.Add(name);lines.Add(value); }
                else lines.Add(name.TrimEnd(':','*','_','~',(char)96,' ') + ": "+value);
            }
        }
        AddComponents(m,lines);
        return string.Join("\n",lines).Trim();
    }

    public static async Task Read(JsonElement m,string server,DiscordRoute route,string channel,int[] slots,
        bool singleChannel,SyncBatch batch,Dictionary<string,string> sources,Func<string,Task<HookLookup>> lookup)
    {
        int ordinal=++batch.Received;
        string id=Str(m,"id"),hook=Str(m,"webhook_id");
        int kind=Number(m,"type"),flags=Number(m,"flags");
        bool cross=(flags&Crosspost)!=0;
        bool hasRef=Obj(m,"message_reference",out var reference);
        string sg=Str(reference,"guild_id"),sc=Str(reference,"channel_id"),sm=Str(reference,"message_id");
        bool hasAuthor=Obj(m,"author",out var author);
        string authorId=Str(author,"id");
        bool known=hasAuthor&&authorId==route.Publisher;
        bool bot=hasAuthor&&author.TryGetProperty("bot",out var b)&&b.ValueKind==JsonValueKind.True;
        bool trustedAuthor=known && (bot || !Present(author,"bot"));
        var pinned=route.Subscriptions.SingleOrDefault(x=>x.Destination==channel);
        string authorClass=known?"Nova Bot":authorId==""?"нет":authorId==hook?"вебхук":bot?"иной бот":"другой";
        string info=$"№{ordinal} · type={kind} · flags={flags} · webhook_id={(hook==""?"нет":"есть")} · author.id={authorClass} · bot={(bot?"+":"−")}"+
            $" · message_reference={(hasRef?$"g{Bit(sg)} c{Bit(sc)} m{Bit(sm)}":"нет")} · content={(string.IsNullOrWhiteSpace(Str(m,"content"))?"нет":"есть")} · embeds={ArrayOf(m,"embeds").Count()}";
        static string Bit(string id)=>ValidId(id)?"+":"−";
        void Skip(string reason)
        {
            batch.Note(reason);
            batch.Diagnostics.Add(info+"\nПропущено • "+reason);
        }

        if(Str(m,"channel_id")!=channel || (Str(m,"guild_id") is {Length:>0} g && g!=route.Guild))
        {Skip("Другой канал или сервер");return;}
        if(!ValidId(id)||!DateTimeOffset.TryParse(Str(m,"timestamp"),out var at)||flags<0||kind<0||
           (Present(m,"webhook_id")&&!ValidId(hook))||(!hasRef&&Present(m,"message_reference")) ||
           (Present(reference,"guild_id")&&!ValidId(sg)) || (Present(reference,"channel_id")&&!ValidId(sc)) ||
           (Present(reference,"message_id")&&!ValidId(sm)))
        {Skip("Некорректные метаданные сообщения");return;}
        if((flags&Deleted)!=0){Skip("Discord пометил оригинал как удалённый");return;}
        if(Number(reference,"type")!=0 || ArrayOf(m,"message_snapshots").Any()){Skip("Пересылка пользователя или снимок сообщения");return;}
        if(kind==12 && !cross && hook==""){Skip("Служебное событие создания подписки");return;}
        if(sc==channel || kind==19 && !cross && hook==""){Skip("Ответ или комментарий в канале");return;}
        if(!cross && hook=="" && !trustedAuthor){Skip("Автор не совпадает с Nova Bot");return;}

        bool linked=sc!="" && sc!=channel;
        bool boundHook=pinned!=null && hook!="" && pinned.Webhook==hook;
        bool follow=cross || hook!="" || linked;
        if(!follow && (hasRef || kind is not (0 or 20 or 23))){Skip("Служебное сообщение либо ответ");return;}
        if(follow && pinned!=null && ((sg!=""&&sg!=pinned.SourceGuild)||(sc!=""&&sc!=pinned.SourceChannel)||
            (hook!=""&&pinned.Webhook!=""&&!boundHook)))
        {Skip("Источник не совпадает с доверенной подпиской");return;}
        if(sg==""&&linked && sources.TryGetValue(sc,out var fromEvent))sg=fromEvent;
        if(sg==""&&pinned!=null&&sc==pinned.SourceChannel)sg=pinned.SourceGuild;
        if(cross && boundHook && sc==""&&sg==pinned!.SourceGuild)sc=pinned.SourceChannel;
        if(cross)batch.DetectedFollows++;
        try
        {
            string body=Body(m);
            if(body.Length==0)
            {
                batch.Empty++;
                Skip(ArrayOf(m,"attachments").Any()?"Нет текста, есть вложение • проверьте формат и Message Content":
                    "Пустые content и embeds • проверьте Message Content Intent");
                return;
            }
            var groups=PublicationParser.Split(body,slots,singleChannel);
            int rows=groups.Items.Sum(p=>p.Value.Count);
            info+=$" · секций={groups.Items.Count} · строк цен={rows}";
            if(groups.Items.Count==0 || groups.Conflicts!=0 || groups.Unassigned!=0 || groups.InvalidRows!=0)
            {
                Skip(groups.Conflicts>0?"Конфликт цен в разделе":groups.Unassigned>0?"Не определён заголовок скупщика":
                    groups.InvalidRows>0?"Неподдерживаемый формат строк цен":"Нет строк цен известного формата");
                return;
            }
            string? original=null;
            if(follow)
            {
                bool matchingFollowEvent=linked && hook!="" && ValidId(sm) && sg!="" && sources.GetValueOrDefault(sc)==sg;
                bool evidence=cross || trustedAuthor&&linked || boundHook&&linked&&ValidId(sm) || matchingFollowEvent;
                if(hook!="" && (!evidence || sc=="" || sg==""))
                {
                    var verified=await lookup(hook);
                    if(verified.Source is not Follow f){Skip(verified.Reason);return;}
                    if(sg!=""&&sg!=f.SourceGuild || sc!=""&&sc!=f.SourceChannel)
                    {Skip("Источник вебхука противоречит ссылке сообщения");return;}
                    sg=f.SourceGuild;sc=f.SourceChannel;evidence=true;
                    info+=" · Channel Follower подтверждён API";
                }
                if(!evidence){Skip("Недостаточно признаков официальной подписки");return;}
                if(!cross)batch.DetectedFollows++;
                var source=new Follow(channel,sg,sc,hook);
                if(!source.Valid() || pinned!=null && (sg!=pinned.SourceGuild||sc!=pinned.SourceChannel))
                {Skip("Нет проверяемой пары исходный сервер / канал или источник изменился");return;}
                if(sm!="")original=sc+"/"+sm;
                if(!trustedAuthor && pinned==null)
                {
                    if(!batch.Candidates.Any(x=>x.Source==source))batch.Candidates.Add(new(source,sm));
                    batch.Pending++;
                    Skip("Подтвердите источник");
                    return;
                }
            }
            batch.Note("Разные или недопустимые цены в секции",groups.Conflicts);
            batch.Note("Не определён или не назначен скупщик",groups.Unassigned);
            batch.Note("Повреждённые строки цен",groups.InvalidRows);
            DateTimeOffset? edited=DateTimeOffset.TryParse(Str(m,"edited_timestamp"),out var edit)&&edit>at?edit:null;
            // Publication time must come from the original, never from delivery of a copy.
            if(follow)
            {
                if(sm!="") at=DateTimeOffset.FromUnixTimeMilliseconds((long)(ulong.Parse(sm)>>22)+1420070400000L);
                else
                {
                    var stamp=Regex.Match(body,@"(?i)изменение цен у скупщиков[^0-9]{0,20}(\d{2}\.\d{2}\.\d{4} \d{2}:\d{2}) МСК");
                    if(!DateTimeOffset.TryParseExact(stamp.Groups[1].Value+" +03:00","dd.MM.yyyy HH:mm zzz",
                        System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out at))return;
                }
            }
            foreach(var (buyer,quotes) in groups.Items)
                batch.Posts.Add(new(server,Feed.Discord,buyer,channel+"/"+id,at.ToOffset(TimeSpan.FromHours(3)),quotes,edited,original));
            if(groups.Items.Count==4 && rows==52)
            {
                try
                {
                    var snapshot=Snapshot.Latest(batch.Posts.TakeLast(4));
                    batch.AuditReports[channel+"/"+id]=Audit.Compare(snapshot,body,original!=null);
                }
                catch(InvalidDataException) { /* incomplete quotes are ineligible */ }
            }
            batch.Recognized++;
            if(follow)batch.ViaFollow++;
            batch.Diagnostics.Add(info+"\nПринято • "+(follow?"подписка":"Nova Bot")+
                $" · конфликтов={groups.Conflicts} · не назначено={groups.Unassigned} · ошибок строк={groups.InvalidRows}");
        }
        catch(RegexMatchTimeoutException){Skip("Превышено время разбора");}
        catch(InvalidDataException){Skip("Неподдерживаемый размер публикации");}
    }
}
