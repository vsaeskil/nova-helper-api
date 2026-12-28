using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nova.Core;

public sealed record CentralRow(int Buyer, string Id, string Name, int Normal, int? Bonus);
public sealed record CentralPrices(int Schema, DateTimeOffset PublishedAt, DateTimeOffset? EditedAt, CentralRow[] Prices)
{
    public const string Url = "https://vsaeskil.github.io/nova-helper-api/prices.json";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false,
        NumberHandling = JsonNumberHandling.Strict, PropertyNameCaseInsensitive = false
    };
    public static HttpClient Transport() => new(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false })
        { Timeout=TimeSpan.FromSeconds(15), MaxResponseContentBufferSize=65536 };
    public static async Task<CentralPrices?> Fetch(HttpClient http, CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,Url);
        request.Headers.CacheControl=new(){NoCache=true};
        using var response=await http.SendAsync(request,ct);
        if(response.StatusCode==HttpStatusCode.NotFound)return null;
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsByteArrayAsync(ct));
    }
    public static CentralPrices Parse(byte[] bytes) =>
        (JsonSerializer.Deserialize<CentralPrices>(bytes,Json) ?? throw new InvalidDataException()).Validate();
    public byte[] Encode()=>JsonSerializer.SerializeToUtf8Bytes(Validate(),Json);
    public CentralPrices Validate()
    {
        var limit=DateTimeOffset.UtcNow.AddMinutes(2);
        if(Schema!=1 || PublishedAt.Year<2020 || PublishedAt>limit || EditedAt<=PublishedAt ||
            EditedAt>limit || Prices is not {Length:52})throw new InvalidDataException();
        var seen=new HashSet<(int,string)>();
        foreach(var p in Prices)
            if(p==null || p.Buyer is <1 or >4 || !seen.Add((p.Buyer,p.Id)) ||
                !BuyerCatalog.Items(p.Buyer==4).Any(x=>x.Id==p.Id && x.Name==p.Name) ||
                p.Normal is <1 or >999999999 || p.Bonus is <1 or >999999999 ||
                p.Buyer!=4 && p.Bonus==null)throw new InvalidDataException();
        return this;
    }
    public bool NewerThan(DateTimeOffset time, DateTimeOffset? edit) =>
        PublishedAt>time || PublishedAt==time && EditedAt>(edit??time);
    public Publication[] ToPosts(string server) => Validate().Prices.GroupBy(x=>x.Buyer)
        .Select(g=>new Publication(server,Feed.Discord,g.Key,"pages/"+PublishedAt.UtcTicks,
            PublishedAt.ToOffset(TimeSpan.FromHours(3)),g.ToDictionary(x=>x.Id,x=>new Quote(x.Normal,x.Bonus)),EditedAt)).ToArray();
}
