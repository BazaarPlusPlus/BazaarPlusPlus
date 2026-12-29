#nullable enable
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.NetworkLatency;

public static class EdgeLocations
{
    private static readonly IReadOnlyDictionary<
        string,
        (string En, string ZhCn, string ZhTw)
    > Cities = new Dictionary<string, (string En, string ZhCn, string ZhTw)>(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["NRT"] = ("Tokyo", "东京", "東京"),
        ["HND"] = ("Tokyo", "东京", "東京"),
        ["KIX"] = ("Osaka", "大阪", "大阪"),
        ["FUK"] = ("Fukuoka", "福冈", "福岡"),
        ["OKA"] = ("Okinawa", "冲绳", "沖繩"),
        ["HKG"] = ("Hong Kong", "香港", "香港"),
        ["MFM"] = ("Macau", "澳门", "澳門"),
        ["TPE"] = ("Taipei", "台北", "台北"),
        ["KHH"] = ("Kaohsiung", "高雄", "高雄"),
        ["ICN"] = ("Seoul", "首尔", "首爾"),
        ["SIN"] = ("Singapore", "新加坡", "新加坡"),
        ["KUL"] = ("Kuala Lumpur", "吉隆坡", "吉隆坡"),
        ["BKK"] = ("Bangkok", "曼谷", "曼谷"),
        ["MNL"] = ("Manila", "马尼拉", "馬尼拉"),
        ["SGN"] = ("Ho Chi Minh City", "胡志明市", "胡志明市"),
        ["HAN"] = ("Hanoi", "河内", "河內"),
        ["CGK"] = ("Jakarta", "雅加达", "雅加達"),
        ["BOM"] = ("Mumbai", "孟买", "孟買"),
        ["DEL"] = ("New Delhi", "新德里", "新德里"),
        ["MAA"] = ("Chennai", "金奈", "清奈"),
        ["DXB"] = ("Dubai", "迪拜", "杜拜"),
        ["SHA"] = ("Shanghai", "上海", "上海"),
        ["PVG"] = ("Shanghai", "上海", "上海"),
        ["PEK"] = ("Beijing", "北京", "北京"),
        ["CAN"] = ("Guangzhou", "广州", "廣州"),
        ["SZX"] = ("Shenzhen", "深圳", "深圳"),
        ["HGH"] = ("Hangzhou", "杭州", "杭州"),
        ["CTU"] = ("Chengdu", "成都", "成都"),
        ["CKG"] = ("Chongqing", "重庆", "重慶"),
        ["WUH"] = ("Wuhan", "武汉", "武漢"),
        ["XIY"] = ("Xi'an", "西安", "西安"),
        ["TSN"] = ("Tianjin", "天津", "天津"),
        ["TAO"] = ("Qingdao", "青岛", "青島"),
        ["FOC"] = ("Fuzhou", "福州", "福州"),
        ["CGO"] = ("Zhengzhou", "郑州", "鄭州"),
        ["SYD"] = ("Sydney", "悉尼", "雪梨"),
        ["MEL"] = ("Melbourne", "墨尔本", "墨爾本"),
        ["BNE"] = ("Brisbane", "布里斯班", "布里斯本"),
        ["PER"] = ("Perth", "珀斯", "伯斯"),
        ["AKL"] = ("Auckland", "奥克兰", "奧克蘭"),
        ["LAX"] = ("Los Angeles", "洛杉矶", "洛杉磯"),
        ["SJC"] = ("San Jose", "圣何塞", "聖荷西"),
        ["SFO"] = ("San Francisco", "旧金山", "舊金山"),
        ["SEA"] = ("Seattle", "西雅图", "西雅圖"),
        ["PDX"] = ("Portland", "波特兰", "波特蘭"),
        ["PHX"] = ("Phoenix", "凤凰城", "鳳凰城"),
        ["DEN"] = ("Denver", "丹佛", "丹佛"),
        ["DFW"] = ("Dallas", "达拉斯", "達拉斯"),
        ["ORD"] = ("Chicago", "芝加哥", "芝加哥"),
        ["ATL"] = ("Atlanta", "亚特兰大", "亞特蘭大"),
        ["MIA"] = ("Miami", "迈阿密", "邁阿密"),
        ["IAD"] = ("Washington DC", "华盛顿", "華盛頓"),
        ["EWR"] = ("New York", "纽约", "紐約"),
        ["JFK"] = ("New York", "纽约", "紐約"),
        ["BOS"] = ("Boston", "波士顿", "波士頓"),
        ["YYZ"] = ("Toronto", "多伦多", "多倫多"),
        ["YVR"] = ("Vancouver", "温哥华", "溫哥華"),
        ["YUL"] = ("Montreal", "蒙特利尔", "蒙特婁"),
        ["MEX"] = ("Mexico City", "墨西哥城", "墨西哥城"),
        ["GRU"] = ("São Paulo", "圣保罗", "聖保羅"),
        ["LHR"] = ("London", "伦敦", "倫敦"),
        ["MAN"] = ("Manchester", "曼彻斯特", "曼徹斯特"),
        ["DUB"] = ("Dublin", "都柏林", "都柏林"),
        ["AMS"] = ("Amsterdam", "阿姆斯特丹", "阿姆斯特丹"),
        ["FRA"] = ("Frankfurt", "法兰克福", "法蘭克福"),
        ["CDG"] = ("Paris", "巴黎", "巴黎"),
        ["MRS"] = ("Marseille", "马赛", "馬賽"),
        ["MAD"] = ("Madrid", "马德里", "馬德里"),
        ["MXP"] = ("Milan", "米兰", "米蘭"),
        ["ZRH"] = ("Zurich", "苏黎世", "蘇黎世"),
        ["VIE"] = ("Vienna", "维也纳", "維也納"),
        ["PRG"] = ("Prague", "布拉格", "布拉格"),
        ["WAW"] = ("Warsaw", "华沙", "華沙"),
        ["CPH"] = ("Copenhagen", "哥本哈根", "哥本哈根"),
        ["ARN"] = ("Stockholm", "斯德哥尔摩", "斯德哥爾摩"),
        ["HEL"] = ("Helsinki", "赫尔辛基", "赫爾辛基"),
        ["DME"] = ("Moscow", "莫斯科", "莫斯科"),
        ["SVO"] = ("Moscow", "莫斯科", "莫斯科"),
        ["IST"] = ("Istanbul", "伊斯坦布尔", "伊斯坦堡"),
    };

    public static (string? City, string? Code) Resolve(
        string? popCode,
        string languageCode,
        BppChineseLocaleMode chineseMode
    )
    {
        if (string.IsNullOrWhiteSpace(popCode))
            return (null, null);

        var code = popCode.Trim().ToUpperInvariant();
        if (!Cities.TryGetValue(code, out var entry))
            return (null, code);

        var city = new LocalizedTextSet(entry.En, entry.ZhCn, entry.ZhTw).Resolve(
            languageCode,
            chineseMode
        );
        return (city, code);
    }
}
