using System;
using System.Collections.Generic;
using System.Linq;

namespace Brio.Resources.Extra;

public sealed class PropInfo(string number, string[] names, string[] descriptions)
{
    public string Number { get; } = number;
    public string NumberLabel { get; } = number.Replace("/", " / ");
    public string[] Names { get; } = names;
    public string[] Descriptions { get; } = descriptions;

    private string? Translation(string name)
        => Localize.GetNullable($"propModels.{Number}") ?? Localize.GetNullable($"propNames.{name}");

    public string? LocalName => Translation(Names[0]);
    public string EnglishName => Names[0].Replace('\uFFFD', ' ');
    public string DisplayName => Bilingual(LocalName, EnglishName);
    public string? Description => Descriptions.Length == 0 ? null
        : Localize.Get($"propDescriptions.{Descriptions[0]}", Descriptions[0]);

    private static string Bilingual(string? translation, string original)
        => string.IsNullOrEmpty(translation) || translation == original ? original : $"{translation} ({original})";

    public IEnumerable<string> Details()
    {
        yield return DisplayName;
        yield return NumberLabel;
        foreach(var name in Names.Skip(1))
            yield return Bilingual(Translation(name), name);
        foreach(var description in Descriptions)
            if(!Names.Contains(description))
                yield return Bilingual(Localize.GetNullable($"propDescriptions.{description}"), description);
    }

    public bool Matches(string search)
    {
        if(string.IsNullOrWhiteSpace(search))
            return true;

        var query = search.Trim();
        if(char.IsAsciiDigit(query[0]))
        {
            // Accept the notebook's slashes, the old comma format and plain space-separated fields.
            var fields = query.Split(['/', ',', '，', '／', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if(fields.Length > 1 && fields.All(s => s.All(char.IsAsciiDigit)))
            {
                var prefix = string.Join('/', fields);
                return Number == prefix || (fields.Length == 2 && Number.StartsWith(prefix + "/", StringComparison.Ordinal));
            }
            if(Number.Contains(query, StringComparison.Ordinal))
                return true;
        }

        bool Has(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        foreach(var name in Names)
            if(Has(name) || Has(Translation(name)) || Has(Localize.GetNullable($"propAliases.{name}")))
                return true;
        foreach(var description in Descriptions)
            if(Has(description) || Has(Localize.GetNullable($"propDescriptions.{description}")))
                return true;
        return query.Contains('(') && Has(DisplayName);
    }
}
