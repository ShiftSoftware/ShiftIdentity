using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

// Writes the auth pages' Arabic, Kurdish and Russian texts, looked up in the Identity resources of ShiftFrameworkLocalization.
static class Translations
{
    static readonly Dictionary<string, string> ResourceFiles = new()
    {
        ["ar"] = "Resource.ar-IQ.resx",
        ["ku"] = "Resource.ku.resx",
        ["ru"] = "Resource.ru.resx",
    };

    // Texts the pages show that the Identity resources do not have yet.
    static readonly Dictionary<string, Dictionary<string, string>> NotInResources = new()
    {
        ["Use another account"] = new() { ["ar"] = "استخدام حساب آخر", ["ku"] = "هەژمارێکی تر بەکاربهێنە", ["ru"] = "Использовать другую учётную запись" },
        ["Signed in as {0}"] = new() { ["ar"] = "تم تسجيل الدخول باسم {0}", ["ku"] = "چوویتە ژوورەوە وەک {0}", ["ru"] = "Вы вошли как {0}" },
    };

    // Single words the pages' code shows, which the sentence search below skips.
    static readonly string[] Words = ["Login", "Show", "Hide"];

    static readonly Regex PageText = new("data-(?:t|label)=\"([^\"]+)\"");
    static readonly Regex QuotedString = new(@"'((?:[^'\\\n]|\\.)*)'|""((?:[^""\\\n]|\\.)*)""");
    static readonly Regex Sentence = new("^[A-Z{].*[a-z]");

    public static void Write(string authPage, string resources, string authPagesSource)
    {
        if (!File.Exists(authPage) || !Directory.Exists(resources))
        {
            Console.WriteLine($"LoginJsGenerator: skipped the translations, they need {Path.GetFullPath(authPage)} and {Path.GetFullPath(resources)}.");
            return;
        }

        var texts = TextsOnThePages(authPage, authPagesSource);
        var folder = Path.Combine(authPagesSource, "i18n");
        Directory.CreateDirectory(folder);
        foreach (var (language, resourceFile) in ResourceFiles)
        {
            var translations = Translate(texts, language, ReadResx(Path.Combine(resources, resourceFile)));
            File.WriteAllText(Path.Combine(folder, language + ".ts"), Module(translations), new UTF8Encoding(false));
            Console.WriteLine($"{language} {translations.Count} of {texts.Count}");
        }

        var english = ReadResx(Path.Combine(resources, "Resource.resx"));
        var missing = texts.Where(text => !english.ContainsKey(text) && !NotInResources.ContainsKey(text)).ToList();
        if (missing.Count > 0)
            Console.WriteLine("Not in the resources yet (shown in English):\n" + string.Join("\n", missing.Select(text => "  " + text)));
    }

    // The page's data-t and data-label texts, and every quoted sentence in the pages' code.
    static List<string> TextsOnThePages(string authPage, string authPagesSource)
    {
        var texts = new HashSet<string>(Words, StringComparer.Ordinal);
        foreach (Match match in PageText.Matches(File.ReadAllText(authPage)))
            texts.Add(WebUtility.HtmlDecode(match.Groups[1].Value));

        foreach (var file in Directory.GetFiles(authPagesSource, "*.ts"))
            foreach (Match match in QuotedString.Matches(File.ReadAllText(file)))
            {
                var text = (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).Replace("\\'", "'");
                if (Sentence.IsMatch(text) && text.Contains(' ')) texts.Add(text);
            }

        return texts.Order(StringComparer.Ordinal).ToList();
    }

    static List<(string English, string Translated)> Translate(List<string> texts, string language, Dictionary<string, string> resource)
    {
        var translations = new List<(string English, string Translated)>();
        foreach (var text in texts)
        {
            var translated = NotInResources.TryGetValue(text, out var own) && own.TryGetValue(language, out var ownTranslation)
                ? ownTranslation
                : resource.GetValueOrDefault(text);
            if (!string.IsNullOrEmpty(translated) && translated != text) translations.Add((text, translated));
        }
        return translations;
    }

    static string Module(List<(string English, string Translated)> translations)
    {
        var entries = translations.Select(entry => $"  {JsonString(entry.English)}: {JsonString(entry.Translated)}");
        var strings = translations.Count == 0 ? "{}" : "{\n" + string.Join(",\n", entries) + "\n}";
        return $"const strings: Record<string, string> = {strings};\n\nexport default strings;\n";
    }

    static Dictionary<string, string> ReadResx(string file)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var data in XDocument.Load(file).Root!.Elements("data"))
            if (data.Attribute("name") is { } name && data.Element("value") is { } value) entries[name.Value] = value.Value;
        return entries;
    }

    // Escapes only what JSON requires, so the Arabic, Kurdish and Russian texts stay readable in the files.
    static string JsonString(string text)
    {
        var json = new StringBuilder("\"");
        foreach (var c in text)
            json.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '\b' => "\\b",
                '\f' => "\\f",
                < ' ' => $"\\u{(int)c:x4}",
                _ => c.ToString(),
            });
        return json.Append('"').ToString();
    }
}
