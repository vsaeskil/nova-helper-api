using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Nova.Core;

public sealed class DiscordFailure(string message,int status=0) : Exception(message) {public int Status=>status;}
public sealed partial class DiscordClient(HttpClient client)
{
    readonly SemaphoreSlim throttle = new(1, 1);
    DateTimeOffset retry, nextRequest;
    public static HttpClient Transport() => new(new HttpClientHandler { AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 4_000_000 };
    async Task<JsonElement> Get(string path, string token, CancellationToken cancel)
    {
        await throttle.WaitAsync(cancel);
        try
        {
            var wait = nextRequest - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, cancel);
            return await Request(path, token, cancel);
        }
        finally { throttle.Release(); }
    }
    async Task<JsonElement> Request(string path, string token, CancellationToken cancel)
    {
        if (DateTimeOffset.UtcNow < retry) throw new DiscordFailure("Ограничение Discord. Повторите позже.");
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://discord.com/api/v10/" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bot", token);
        request.Headers.UserAgent.ParseAdd("DiscordBot (https://discord.com/developers/docs, 0.7)");
        using var response = await client.SendAsync(request, cancel);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var pause = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1);
            try
            {
                using var limit = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel));
                if (limit.RootElement.TryGetProperty("retry_after", out var after) && after.ValueKind == JsonValueKind.Number &&
                   after.TryGetDouble(out var delay) && delay > 0 && delay < 86400)
                    pause = TimeSpan.FromSeconds(Math.Max(delay, response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 0));
            }
            catch (JsonException) { }
            retry = DateTimeOffset.UtcNow + pause;
            throw new DiscordFailure("Discord ограничил частоту запросов. Повторите позже.");
        }
        if (!response.IsSuccessStatusCode) throw new DiscordFailure((int)response.StatusCode switch
        {
            401 => "Бот не авторизован. Проверьте токен бота.",
            403 => "Нет прав на просмотр канала или истории.",
            404 => "Канал недоступен. Проверьте ID.",
            _ => $"Ошибка Discord HTTP {(int)response.StatusCode}."
        },(int)response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel));
        if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var values) && values.Contains("0")
            && response.Headers.TryGetValues("X-RateLimit-Reset-After", out var waits)
            && double.TryParse(waits.First(), System.Globalization.CultureInfo.InvariantCulture, out var seconds))
            nextRequest = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 86400));
        return doc.RootElement.Clone();
    }
    static string Str(JsonElement obj, string key) => obj.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    public record Choice(string Id, string Name);
    public async Task<Choice[]> Discover(string token, string guild, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Any(char.IsWhiteSpace)) throw new DiscordFailure("Введите токен бота.");
        if (guild != "" && !DiscordRoute.Snowflake(guild)) throw new DiscordFailure("Проверьте ID сервера.");
        var me = await Get("users/@me", token, ct);
        if (!me.TryGetProperty("bot", out var bot) || bot.ValueKind != JsonValueKind.True)
            throw new DiscordFailure("Разрешена только авторизация бота.");
        var result = await Get(guild == "" ? "users/@me/guilds?limit=200" : $"guilds/{guild}/channels", token, ct);
        return result.EnumerateArray().Where(o => guild == "" || (o.GetProperty("type").GetInt32() is 0 or 5 && Str(o, "guild_id") == guild))
            .Select(o => new Choice(Str(o, "id"), Str(o, "name"))).Where(x => DiscordRoute.Snowflake(x.Id)).OrderBy(x => x.Name).ToArray();
    }

    public async Task<SyncBatch> Read(string server, DiscordRoute route, string token, bool probe, CancellationToken ct,
        Func<string, string?>? latest = null, bool rescan = false, bool startup = false)
    {
        if (!route.Enabled || !route.Valid() || string.IsNullOrWhiteSpace(token) || token.Any(char.IsWhiteSpace))
            throw new DiscordFailure("Требуются разрешение, ID сервера, канала, автора и токен бота.");
        var me = await Get("users/@me", token, ct);
        if (!me.TryGetProperty("bot", out var bot) || bot.ValueKind != JsonValueKind.True)
            throw new DiscordFailure("Разрешена только авторизация бота.");
        string[] channels = route.Channels();
        var destinations = channels.Where(x => x != "").Distinct().ToArray();
        var result = new SyncBatch();
        foreach (var channel in destinations)
        {
            var meta = await Get("channels/" + channel, token, ct);
            if (Str(meta, "id") != channel || Str(meta, "guild_id") != route.Guild)
                throw new DiscordFailure("Канал не принадлежит указанному серверу Discord.");
            var slots = Enumerable.Range(1, 4).Where(i => channels[i - 1] == channel).ToArray();
            var sources=new Dictionary<string,string>();
            var VerifyHook=Verifier(route.Guild,channel,token,ct);
            string before = "";
            string? last = latest?.Invoke(channel);
            int pages = rescan ? 20 : 5;
            var seen = new HashSet<string>();
            for (int i = 0; i < pages; i++)
            {
                ct.ThrowIfCancellationRequested();
                var batch = await Get($"channels/{channel}/messages?limit={(probe ? 1 : 100)}" + before, token, ct);
                if (batch.ValueKind != JsonValueKind.Array) throw new DiscordFailure("Неожиданный формат истории Discord.");
                foreach(var message in batch.EnumerateArray())DiscordMessages.CollectFollow(message,route.Guild,channel,sources);
                string oldest = "";
                foreach (var m in batch.EnumerateArray())
                {
                    if (m.ValueKind != JsonValueKind.Object) { result.Received++; result.Note("Повреждённая запись");result.Diagnostics.Add($"№{result.Received} • повреждённая запись"); continue; }
                    oldest = Str(m, "id");
                    if (DiscordRoute.Snowflake(oldest) && !seen.Add(oldest)) continue;
                    await DiscordMessages.Read(m,server,route,channel,slots,destinations.Length==1,result,sources,VerifyHook);
                }
                if (probe || batch.GetArrayLength() < 100) break;
                if (!rescan && (last != null ? seen.Contains(last) : !startup)) break;
                if (!DiscordRoute.Snowflake(oldest) || before == "&before=" + oldest)
                    throw new DiscordFailure("Не удалось продолжить чтение истории. Проверьте ответы Discord.");
                if (i == pages - 1) result.Limited = true;
                before = "&before=" + oldest;
            }
        }
        return result;
    }

    Func<string,Task<HookLookup>> Verifier(string guild,string channel,string token,CancellationToken ct)
    {
        var checkedHooks=new Dictionary<string,HookLookup>();
        bool forbidden=false;
        async Task<HookLookup> VerifyHook(string hook)
        {
            if(checkedHooks.TryGetValue(hook,out var found))return found;
            const string denied="Не удалось проверить тип вебхука • Discord 403, не хватает доступа к метаданным";
            if(forbidden)return new(null,denied);
            if(checkedHooks.Count>=8)return new(null,"Лимит проверок вебхуков за один опрос");
            try
            {
                // Bot endpoint only. Never read or persist webhook credentials.
                var data=await Get("webhooks/"+hook,token,ct);
                var source=DiscordMessages.Webhook(data,guild,channel,hook);
                return checkedHooks[hook]=new(source,source==null?"Вебхук не подтверждён как Channel Follower этого канала":"");
            }
            catch(DiscordFailure ex) when(ex.Status is 403 or 404)
            {
                forbidden=ex.Status==403;
                return checkedHooks[hook]=new(null,forbidden?denied:"Discord не нашёл вебхук подписки");
            }
        }
        return VerifyHook;
    }
}
