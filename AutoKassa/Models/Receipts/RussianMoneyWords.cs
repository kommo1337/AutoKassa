using System.Globalization;

namespace AutoKassa.Models.Receipts;

public static class RussianMoneyWords
{
    private static readonly string[] Units = { "ноль", "один", "два", "три", "четыре", "пять", "шесть", "семь", "восемь", "девять" };
    private static readonly string[] FeminineUnits = { "ноль", "одна", "две", "три", "четыре", "пять", "шесть", "семь", "восемь", "девять" };
    private static readonly string[] Teens = { "десять", "одиннадцать", "двенадцать", "тринадцать", "четырнадцать", "пятнадцать", "шестнадцать", "семнадцать", "восемнадцать", "девятнадцать" };
    private static readonly string[] Tens = { "", "", "двадцать", "тридцать", "сорок", "пятьдесят", "шестьдесят", "семьдесят", "восемьдесят", "девяносто" };
    private static readonly string[] Hundreds = { "", "сто", "двести", "триста", "четыреста", "пятьсот", "шестьсот", "семьсот", "восемьсот", "девятьсот" };

    public static string Format(decimal amount)
    {
        amount = decimal.Round(Math.Abs(amount), 2, MidpointRounding.AwayFromZero);
        var rubles = decimal.ToInt64(decimal.Truncate(amount));
        var kopecks = (int)((amount - rubles) * 100);
        return $"{NumberToWords(rubles, false)} {Plural(rubles, "рубль", "рубля", "рублей")} {kopecks:00} {Plural(kopecks, "копейка", "копейки", "копеек")}";
    }

    private static string NumberToWords(long value, bool feminine)
    {
        if (value < 1000)
            return BelowThousand((int)value, feminine);

        var groups = new List<int>();
        while (value > 0)
        {
            groups.Add((int)(value % 1000));
            value /= 1000;
        }

        var names = new[]
        {
            ("", "", ""),
            ("тысяча", "тысячи", "тысяч"),
            ("миллион", "миллиона", "миллионов"),
            ("миллиард", "миллиарда", "миллиардов"),
            ("триллион", "триллиона", "триллионов")
        };
        var parts = new List<string>();
        for (var i = groups.Count - 1; i >= 0; i--)
        {
            if (groups[i] == 0) continue;
            parts.Add(BelowThousand(groups[i], i == 1));
            if (i > 0) parts.Add(Plural(groups[i], names[i].Item1, names[i].Item2, names[i].Item3));
        }
        return string.Join(' ', parts);
    }

    private static string BelowThousand(int value, bool feminine)
    {
        if (value == 0) return "ноль";
        var parts = new List<string>();
        if (value >= 100) parts.Add(Hundreds[value / 100]);
        value %= 100;
        if (value >= 10 && value < 20)
        {
            parts.Add(Teens[value - 10]);
        }
        else
        {
            if (value >= 20) parts.Add(Tens[value / 10]);
            var unit = value % 10;
            if (unit > 0) parts.Add((feminine ? FeminineUnits : Units)[unit]);
        }
        return string.Join(' ', parts);
    }

    private static string Plural(long value, string one, string few, string many)
    {
        var n = Math.Abs(value) % 100;
        if (n is >= 11 and <= 19) return many;
        return (n % 10) switch { 1 => one, 2 or 3 or 4 => few, _ => many };
    }
}
