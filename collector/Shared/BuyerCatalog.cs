namespace Nova.Core;

public static class BuyerCatalog
{
    public static readonly Product[] Resources = [
        new("copper","Медь","Box","#E89864"),
        new("emerald","Изумруд","Gem","#40DBA4"),
        new("ruby","Рубин","Gem","#FF6B86"),
        new("diamond","Алмаз","Gem","#6BCBFF"),
        new("petrol","Бензин","Fuel","#FFC36B"),
        new("diesel","Солярка","Fuel","#B7ACFF"),
        new("kerosene","Керосин","Fuel","#FF9274"),
        new("cash","Фальшивые деньги","Cash","#89CF9D"),
        new("perch","Окунь","Fish","#6BB0FC"),
        new("carp","Карп","Fish","#FFB160"),
        new("trout","Форель","Fish","#FF909C"),
        new("salmon","Лосось","Fish","#FF786C"),
        new("pearl","Жемчуг","Pearl","#DDC8FF"),
        new("hide","Шкура","Box","#EABA85"),
        new("prime","Идеальное мясо","Box","#FF8693"),
        new("meat","Хорошее мясо","Box","#E58978")
    ];
    public static readonly Product[] Food = [
        new("food/cabbage","Капуста","Cabbage","#74D99A"),
        new("food/pumpkin","Тыква","Pumpkin","#FFA24D"),
        new("food/tangerines","Мандарины","Citrus","#FFBB61"),
        new("food/pineapples","Ананасы","Pineapple","#D7CD55")
    ];
    public static Product[] Items(bool food) => food ? Food : Resources;
}
public record Product(string Id, string Name, string Icon, string Color);
