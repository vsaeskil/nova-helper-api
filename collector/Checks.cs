using Nova.Core;
using System.Text;
using System.Text.Json;

internal static class Checks
{
    internal static async Task Run()
    {
        int count=0;
        void Check(bool success){if(!success)throw new Exception("Check failed: "+(count+1));count++;}
        void Invalid(Action action)
        {
            try { action(); }
            catch(Exception e) when(e is InvalidDataException or JsonException){count++;return;}
            throw new Exception("Invalid data accepted");
        }
        var route=new DiscordRoute("11","12","13","13","13","13",true){Subscriptions=[new("13","14","15","16")]};
        var stamp=new DateTimeOffset(2025,2,1,7,5,0,TimeSpan.Zero);
        string snowflake=((stamp.ToUnixTimeMilliseconds()-1420070400000L)<<22).ToString();
        string body="PRIVATE\n"+string.Join("\n",Enumerable.Range(1,4).Select(b=>
            (b==4?"Скупщик продуктов":"**Скупщик сырья №"+b+"**")+"\n"+
            string.Join("\n",BuyerCatalog.Items(b==4).Select(x=>x.Name+": $35"+(b==4?"":" ($41)")))));
        async Task<List<Publication>> Read(string hook="16",string origin="15",string author="16",string? text=null)
        {
            var batch=new SyncBatch();
            var m=JsonSerializer.SerializeToElement(new {id="101",type=0,flags=hook==""?0:2,channel_id="13",
                timestamp=stamp.AddMinutes(4),author=new{id=author,bot=true},webhook_id=hook==""?null:hook,
                message_reference=hook==""?null:new{guild_id="14",channel_id=origin,message_id=snowflake},
                embeds=new[]{new{description=text??body}}});
            await DiscordMessages.Read(m,"local",route,"13",[1,2,3,4],true,batch,new(),_=>throw new Exception());
            return batch.Posts;
        }
        var posts=await Read();
        Check(posts.Count==4);
        Check((await Read(origin:"17")).Count==0);
        Check((await Read(hook:"18")).Count==0);
        Check((await Read(hook:"",author:"21")).Count==0);
        Check((await Read(hook:"",author:"12")).Count==4);
        Check((await Read(text:"чат")).Count==0);
        var data=Snapshot.Latest(posts);
        Check(data.PublishedAt==stamp && data.Prices.Length==52);
        Check(data.Prices[0].Normal==35 && data.Prices[0].Bonus==41 && data.Prices[^1].Bonus==null);
        var bytes=data.Encode();
        Check(!Encoding.UTF8.GetString(bytes).Contains("PRIVATE") && !Encoding.UTF8.GetString(bytes).Contains(snowflake));
        Check(CentralPrices.Parse(bytes).ToPosts("local").Sum(x=>x.Quotes.Count)==52);
        Invalid(()=>Snapshot.Latest(posts.Take(3).Append(posts[3] with{Id="other"})));
        Invalid(()=>(data with{Prices=[..data.Prices.Skip(1),data.Prices[^1]]}).Encode());
        Invalid(()=>(data with{Prices=[data.Prices[0] with{Bonus=null},..data.Prices.Skip(1)]}).Encode());
        Invalid(()=>CentralPrices.Parse(Encoding.UTF8.GetBytes("{\"token\":1,"+Encoding.UTF8.GetString(bytes)[1..])));
        Check(!data.NewerThan(stamp,null) && !data.NewerThan(stamp.AddHours(1),null));
        Check((data with{EditedAt=stamp.AddMinutes(1)}).NewerThan(stamp,null));
        Check(Snapshot.Latest(posts.Concat(posts.Take(2).Select(x=>x with{Time=stamp.AddHours(1),Id="other"}))).PublishedAt==stamp);
        Console.WriteLine($"{count} checks passed");
    }
}
