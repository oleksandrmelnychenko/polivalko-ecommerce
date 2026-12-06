using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace PoliValko.Console.Features.PriceBenchmarks.Parsing;

internal sealed class HtmlDocument
{
    public HtmlDocument(string rawHtml, HtmlElement root, IReadOnlyList<HtmlElement> allElements)
    {
        RawHtml = rawHtml;
        Root = root;
        AllElements = allElements;
    }

    public string RawHtml { get; }

    public HtmlElement Root { get; }

    public IReadOnlyList<HtmlElement> AllElements { get; }
}

internal abstract class HtmlNode
{
    public HtmlElement? Parent { get; internal set; }
}

internal sealed class HtmlTextNode(string text) : HtmlNode
{
    public string Text { get; } = text;
}

internal sealed class HtmlElement : HtmlNode
{
    private List<string>? _classTokens;

    public HtmlElement(string tag, Dictionary<string, string> attributes, int startOffset)
    {
        Tag = tag;
        Attributes = attributes;
        StartOffset = startOffset;
        EndOffset = startOffset;
    }

    public string Tag { get; }

    public Dictionary<string, string> Attributes { get; }

    public List<HtmlNode> Children { get; } = [];

    public int StartOffset { get; }

    public int EndOffset { get; internal set; }

    public string? Id => Attributes.TryGetValue("id", out var id) ? id : null;

    public IReadOnlyList<string> Classes
    {
        get
        {
            if (_classTokens is not null)
            {
                return _classTokens;
            }

            if (!Attributes.TryGetValue("class", out var rawClass) || string.IsNullOrWhiteSpace(rawClass))
            {
                _classTokens = [];
                return _classTokens;
            }

            _classTokens = [.. rawClass.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];
            return _classTokens;
        }
    }

    public string? GetAttribute(string name) =>
        Attributes.TryGetValue(name, out var val) ? val : null;

    public bool HasClass(string className)
    {
        foreach (var token in Classes)
        {
            if (token.Equals(className, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public string GetInnerText(bool excludeOldPriceNodes = false)
    {
        var sb = new StringBuilder();
        var stack = new Stack<(HtmlNode Node, bool LeavingBlock)>();
        for (var i = Children.Count - 1; i >= 0; i--)
        {
            stack.Push((Children[i], false));
        }

        while (stack.Count > 0)
        {
            var (node, leavingBlock) = stack.Pop();
            if (leavingBlock)
            {
                sb.Append(' ');
                continue;
            }

            if (node is HtmlTextNode textNode)
            {
                sb.Append(textNode.Text);
                continue;
            }

            if (node is not HtmlElement el)
            {
                continue;
            }

            if (el.Tag is "script" or "style" or "noscript" or "template" or "svg")
            {
                continue;
            }

            if (el.Tag == "br")
            {
                sb.Append(' ');
                continue;
            }

            if (excludeOldPriceNodes && IsOldPriceElement(el))
            {
                continue;
            }

            var addBoundarySpace = IsBlockOrSeparatedTag(el.Tag);
            if (addBoundarySpace)
            {
                sb.Append(' ');
                stack.Push((el, true));
            }

            for (var i = el.Children.Count - 1; i >= 0; i--)
            {
                stack.Push((el.Children[i], false));
            }
        }

        return PriceAndStockExtractor.CollapseWhitespace(sb.ToString());
    }

    public string GetRawInnerText()
    {
        if (Children.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        var stack = new Stack<HtmlNode>();
        for (var i = Children.Count - 1; i >= 0; i--)
        {
            stack.Push(Children[i]);
        }

        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is HtmlTextNode t)
            {
                sb.Append(t.Text);
            }
            else if (node is HtmlElement el)
            {
                for (var i = el.Children.Count - 1; i >= 0; i--)
                {
                    stack.Push(el.Children[i]);
                }
            }
        }

        return sb.ToString();
    }

    public string SliceOuterHtml(string fullHtml)
    {
        if (StartOffset >= 0 && EndOffset > StartOffset && EndOffset <= fullHtml.Length)
        {
            return fullHtml[StartOffset..EndOffset];
        }

        return GetInnerText();
    }

    public IEnumerable<HtmlElement> DescendantsAndSelf()
    {
        var stack = new Stack<HtmlElement>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            yield return current;
            for (var i = current.Children.Count - 1; i >= 0; i--)
            {
                if (current.Children[i] is HtmlElement child)
                {
                    stack.Push(child);
                }
            }
        }
    }

    public IEnumerable<HtmlElement> Descendants()
    {
        var stack = new Stack<HtmlElement>();
        for (var i = Children.Count - 1; i >= 0; i--)
        {
            if (Children[i] is HtmlElement child)
            {
                stack.Push(child);
            }
        }

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            yield return current;
            for (var i = current.Children.Count - 1; i >= 0; i--)
            {
                if (current.Children[i] is HtmlElement child)
                {
                    stack.Push(child);
                }
            }
        }
    }

    internal static bool IsOldPriceElement(HtmlElement el)
    {
        if (el.Tag is "del" or "s" or "strike")
        {
            return true;
        }

        if (el.Attributes.TryGetValue("data-qaid", out var qaid)
            && (qaid.Contains("old", StringComparison.OrdinalIgnoreCase)
                || qaid.Contains("without_discount", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (el.Attributes.TryGetValue("itemprop", out var itemprop)
            && itemprop.Contains("oldprice", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (el.Attributes.TryGetValue("class", out var cls))
        {
            if (cls.Contains("old-price", StringComparison.OrdinalIgnoreCase)
                || cls.Contains("price-old", StringComparison.OrdinalIgnoreCase)
                || cls.Contains("old_price", StringComparison.OrdinalIgnoreCase)
                || cls.Contains("price_old", StringComparison.OrdinalIgnoreCase)
                || cls.Contains("price__old", StringComparison.OrdinalIgnoreCase)
                || cls.Contains("crossed", StringComparison.OrdinalIgnoreCase)
                || cls.Contains("strike", StringComparison.OrdinalIgnoreCase)
                || cls.Contains("regular-price", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBlockOrSeparatedTag(string tag) =>
        tag is "div" or "p" or "li" or "ul" or "ol" or "tr" or "td" or "th"
            or "section" or "article" or "header" or "footer" or "aside" or "main"
            or "h1" or "h2" or "h3" or "h4" or "h5" or "h6"
            or "ins" or "del" or "s" or "strike" or "dd" or "dt" or "option";
}

internal static class HtmlMiniDom
{
    private const int MaxElements = 120_000;

    private static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input",
        "link", "meta", "param", "source", "track", "wbr",
    };

    private static readonly HashSet<string> RawTextTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "textarea",
    };

    public static HtmlDocument Parse(string html)
    {
        var root = new HtmlElement("#document", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), 0);
        if (string.IsNullOrEmpty(html))
        {
            return new HtmlDocument(string.Empty, root, []);
        }

        var allElements = new List<HtmlElement>(256);
        var openStack = new List<HtmlElement>(32) { root };
        var len = html.Length;
        var pos = 0;

        while (pos < len && allElements.Count < MaxElements)
        {
            var lt = html.IndexOf('<', pos);
            if (lt < 0)
            {
                AppendDecodedText(openStack[^1], html.AsSpan(pos));
                pos = len;
                break;
            }

            if (lt > pos)
            {
                AppendDecodedText(openStack[^1], html.AsSpan(pos, lt - pos));
            }

            pos = lt;
            if (pos + 1 >= len)
            {
                AppendDecodedText(openStack[^1], html.AsSpan(pos));
                break;
            }

            var next = html[pos + 1];

            // HTML comment <!-- ... -->
            if (next == '!' && pos + 3 < len && html[pos + 2] == '-' && html[pos + 3] == '-')
            {
                var endComment = html.IndexOf("-->", pos + 4, StringComparison.Ordinal);
                pos = endComment >= 0 ? endComment + 3 : len;
                continue;
            }

            // CDATA <![CDATA[ ... ]]>
            if (next == '!' && pos + 8 < len && html.AsSpan(pos + 1, 8).Equals("![CDATA[", StringComparison.OrdinalIgnoreCase))
            {
                var endCdata = html.IndexOf("]]>", pos + 9, StringComparison.Ordinal);
                if (endCdata >= 0)
                {
                    AppendRawText(openStack[^1], html[(pos + 9)..endCdata]);
                    pos = endCdata + 3;
                }
                else
                {
                    pos = len;
                }

                continue;
            }

            // Declaration <!DOCTYPE ...> or processing instruction <? ... ?>
            if (next is '!' or '?')
            {
                var gt = html.IndexOf('>', pos + 2);
                pos = gt >= 0 ? gt + 1 : len;
                continue;
            }

            // Closing tag </tag>
            if (next == '/')
            {
                var closeStart = pos + 2;
                var gt = html.IndexOf('>', closeStart);
                if (gt < 0)
                {
                    pos = len;
                    break;
                }

                var closeName = html.AsSpan(closeStart, gt - closeStart).Trim().ToString().ToLowerInvariant();
                var spaceIdx = closeName.IndexOfAny([' ', '\t', '\r', '\n', '/']);
                if (spaceIdx > 0)
                {
                    closeName = closeName[..spaceIdx];
                }

                pos = gt + 1;
                if (closeName.Length > 0)
                {
                    for (var s = openStack.Count - 1; s >= 1; s--)
                    {
                        if (openStack[s].Tag == closeName)
                        {
                            for (var pop = openStack.Count - 1; pop >= s; pop--)
                            {
                                openStack[pop].EndOffset = pos;
                                openStack.RemoveAt(pop);
                            }

                            break;
                        }
                    }
                }

                continue;
            }

            // Opening tag <tag ...>
            if (!char.IsLetter(next))
            {
                AppendDecodedText(openStack[^1], "<");
                pos++;
                continue;
            }

            var tagStart = pos;
            pos++; // skip '<'
            var nameStart = pos;
            while (pos < len && !char.IsWhiteSpace(html[pos]) && html[pos] is not '>' and not '/')
            {
                pos++;
            }

            var tagName = html[nameStart..pos].ToLowerInvariant();
            var attrs = ParseAttributes(html, ref pos, out var selfClosing);

            AutoCloseImplicitSiblings(openStack, tagName, tagStart);

            var element = new HtmlElement(tagName, attrs, tagStart);
            var parent = openStack[^1];
            element.Parent = parent;
            parent.Children.Add(element);
            allElements.Add(element);

            if (selfClosing || VoidTags.Contains(tagName))
            {
                element.EndOffset = pos;
                continue;
            }

            if (RawTextTags.Contains(tagName))
            {
                var closeSeq = $"</{tagName}";
                var closeIdx = html.IndexOf(closeSeq, pos, StringComparison.OrdinalIgnoreCase);
                if (closeIdx >= 0)
                {
                    var rawContent = html[pos..closeIdx];
                    if (rawContent.Length > 0)
                    {
                        var textValue = tagName == "textarea" ? WebUtility.HtmlDecode(rawContent) : rawContent;
                        AppendRawText(element, textValue);
                    }

                    var closeGt = html.IndexOf('>', closeIdx + closeSeq.Length);
                    pos = closeGt >= 0 ? closeGt + 1 : len;
                    element.EndOffset = pos;
                }
                else
                {
                    var rawContent = html[pos..];
                    if (rawContent.Length > 0)
                    {
                        AppendRawText(element, rawContent);
                    }

                    pos = len;
                    element.EndOffset = len;
                }

                continue;
            }

            openStack.Add(element);
        }

        for (var s = openStack.Count - 1; s >= 0; s--)
        {
            openStack[s].EndOffset = len;
        }

        return new HtmlDocument(html, root, allElements);
    }

    private static void AutoCloseImplicitSiblings(List<HtmlElement> openStack, string newTag, int offset)
    {
        if (openStack.Count <= 1)
        {
            return;
        }

        var current = openStack[^1].Tag;
        if ((newTag == "li" && current == "li")
            || (newTag is "td" or "th" && current is "td" or "th")
            || (newTag == "tr" && current is "tr" or "td" or "th")
            || (newTag == "option" && current == "option")
            || (newTag is "div" or "p" or "ul" or "ol" or "table" or "section" or "article" && current == "p"))
        {
            if (newTag == "tr" && current is "td" or "th")
            {
                openStack[^1].EndOffset = offset;
                openStack.RemoveAt(openStack.Count - 1);
                if (openStack.Count > 1 && openStack[^1].Tag == "tr")
                {
                    openStack[^1].EndOffset = offset;
                    openStack.RemoveAt(openStack.Count - 1);
                }
            }
            else
            {
                openStack[^1].EndOffset = offset;
                openStack.RemoveAt(openStack.Count - 1);
            }
        }
    }

    private static Dictionary<string, string> ParseAttributes(string html, ref int pos, out bool selfClosing)
    {
        selfClosing = false;
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var len = html.Length;

        while (pos < len)
        {
            while (pos < len && char.IsWhiteSpace(html[pos]))
            {
                pos++;
            }

            if (pos >= len)
            {
                break;
            }

            if (html[pos] == '>')
            {
                pos++;
                break;
            }

            if (html[pos] == '/')
            {
                selfClosing = true;
                pos++;
                if (pos < len && html[pos] == '>')
                {
                    pos++;
                    break;
                }

                continue;
            }

            var attrNameStart = pos;
            while (pos < len && !char.IsWhiteSpace(html[pos]) && html[pos] is not '=' and not '>' and not '/')
            {
                pos++;
            }

            var attrName = html[attrNameStart..pos];
            while (pos < len && char.IsWhiteSpace(html[pos]))
            {
                pos++;
            }

            var attrValue = string.Empty;
            if (pos < len && html[pos] == '=')
            {
                pos++; // skip '='
                while (pos < len && char.IsWhiteSpace(html[pos]))
                {
                    pos++;
                }

                if (pos < len && html[pos] is '"' or '\'')
                {
                    var quote = html[pos++];
                    var valStart = pos;
                    var endQuote = html.IndexOf(quote, pos);
                    if (endQuote >= 0)
                    {
                        attrValue = WebUtility.HtmlDecode(html[valStart..endQuote]);
                        pos = endQuote + 1;
                    }
                    else
                    {
                        attrValue = WebUtility.HtmlDecode(html[valStart..]);
                        pos = len;
                    }
                }
                else
                {
                    var valStart = pos;
                    while (pos < len && !char.IsWhiteSpace(html[pos]) && html[pos] != '>')
                    {
                        pos++;
                    }

                    attrValue = WebUtility.HtmlDecode(html[valStart..pos]);
                }
            }

            if (attrName.Length > 0 && !attrs.ContainsKey(attrName))
            {
                attrs[attrName] = attrValue;
            }
        }

        return attrs;
    }

    private static void AppendDecodedText(HtmlElement parent, ReadOnlySpan<char> span)
    {
        if (span.IsEmpty)
        {
            return;
        }

        var raw = span.ToString();
        var decoded = raw.Contains('&', StringComparison.Ordinal) ? WebUtility.HtmlDecode(raw) : raw;
        AppendRawText(parent, decoded);
    }

    private static void AppendRawText(HtmlElement parent, string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        parent.Children.Add(new HtmlTextNode(text) { Parent = parent });
    }
}

internal static class MiniCssSelector
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    public static string? EvaluateValue(
        HtmlDocument doc,
        string? selectorSpec,
        HtmlElement? scope = null,
        bool excludeOldPriceNodes = false)
    {
        if (string.IsNullOrWhiteSpace(selectorSpec))
        {
            return null;
        }

        var trimmed = selectorSpec.Trim();
        if (trimmed.StartsWith("regex:", StringComparison.OrdinalIgnoreCase))
        {
            var pattern = trimmed[6..].Trim();
            if (pattern.Length == 0)
            {
                return null;
            }

            var haystack = scope is null ? doc.RawHtml : scope.SliceOuterHtml(doc.RawHtml);
            try
            {
                var match = Regex.Match(
                    haystack,
                    pattern,
                    RegexOptions.IgnoreCase | RegexOptions.Singleline,
                    RegexTimeout);
                if (!match.Success)
                {
                    return null;
                }

                var rawVal = match.Groups.Count > 1 && match.Groups[1].Success
                    ? match.Groups[1].Value
                    : match.Value;
                return PriceAndStockExtractor.CleanText(rawVal);
            }
            catch (Exception ex) when (ex is RegexParseException or RegexMatchTimeoutException)
            {
                return null;
            }
        }

        foreach (var alternative in SplitCommaSelectors(trimmed))
        {
            var (cssPart, attrSuffix) = SplitAttributeSuffix(alternative);
            var matched = QueryFirst(doc, cssPart, scope);
            if (matched is null)
            {
                continue;
            }

            if (attrSuffix is not null)
            {
                var attrVal = matched.GetAttribute(attrSuffix);
                if (!string.IsNullOrWhiteSpace(attrVal))
                {
                    return attrVal.Trim();
                }

                continue;
            }

            // If element is <meta> or <input> or <data> with no inner text, intelligently read content/value.
            var text = matched.GetInnerText(excludeOldPriceNodes);
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }

            if (matched.Tag == "meta" && matched.GetAttribute("content") is { Length: > 0 } metaContent)
            {
                return metaContent.Trim();
            }

            if (matched.GetAttribute("content") is { Length: > 0 } fallbackContent)
            {
                return fallbackContent.Trim();
            }

            if (matched.GetAttribute("value") is { Length: > 0 } fallbackValue)
            {
                return fallbackValue.Trim();
            }
        }

        return null;
    }

    public static HtmlElement? QueryFirst(HtmlDocument doc, string selectorSpec, HtmlElement? scope = null)
    {
        foreach (var el in QueryAll(doc, selectorSpec, scope))
        {
            return el;
        }

        return null;
    }

    public static List<HtmlElement> QueryAll(HtmlDocument doc, string? selectorSpec, HtmlElement? scope = null)
    {
        var results = new List<HtmlElement>();
        if (string.IsNullOrWhiteSpace(selectorSpec))
        {
            return results;
        }

        var trimmed = selectorSpec.Trim();
        if (trimmed.StartsWith("regex:", StringComparison.OrdinalIgnoreCase))
        {
            return results;
        }

        var chains = new List<List<SelectorStep>>();
        foreach (var alt in SplitCommaSelectors(trimmed))
        {
            var (cssPart, _) = SplitAttributeSuffix(alt);
            var chain = ParseChain(cssPart);
            if (chain.Count > 0)
            {
                chains.Add(chain);
            }
        }

        if (chains.Count == 0)
        {
            return results;
        }

        var candidates = scope is null ? doc.AllElements : scope.Descendants();
        foreach (var candidate in candidates)
        {
            foreach (var chain in chains)
            {
                if (MatchesChain(candidate, chain, scope))
                {
                    results.Add(candidate);
                    break;
                }
            }
        }

        return results;
    }

    internal static (string CssPart, string? AttributeName) SplitAttributeSuffix(string selector)
    {
        var trimmed = selector.Trim();
        var lastBracket = trimmed.LastIndexOf(']');
        var atIdx = trimmed.LastIndexOf('@');
        if (atIdx > lastBracket && atIdx > 0 && atIdx < trimmed.Length - 1)
        {
            var attrName = trimmed[(atIdx + 1)..].Trim();
            if (attrName.Length > 0 && attrName.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ':'))
            {
                return (trimmed[..atIdx].Trim(), attrName);
            }
        }

        return (trimmed, null);
    }

    private static List<string> SplitCommaSelectors(string selectorList)
    {
        var list = new List<string>();
        var inBracket = false;
        var quote = '\0';
        var start = 0;

        for (var i = 0; i < selectorList.Length; i++)
        {
            var ch = selectorList[i];
            if (quote != '\0')
            {
                if (ch == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (ch is '"' or '\'')
            {
                quote = ch;
            }
            else if (ch == '[')
            {
                inBracket = true;
            }
            else if (ch == ']')
            {
                inBracket = false;
            }
            else if (ch == ',' && !inBracket)
            {
                var part = selectorList[start..i].Trim();
                if (part.Length > 0)
                {
                    list.Add(part);
                }

                start = i + 1;
            }
        }

        var tail = selectorList[start..].Trim();
        if (tail.Length > 0)
        {
            list.Add(tail);
        }

        return list;
    }

    private static List<SelectorStep> ParseChain(string selector)
    {
        var steps = new List<SelectorStep>();
        var pos = 0;
        var len = selector.Length;
        var nextCombinator = Combinator.Descendant;

        while (pos < len)
        {
            while (pos < len && char.IsWhiteSpace(selector[pos]))
            {
                pos++;
            }

            if (pos >= len)
            {
                break;
            }

            if (selector[pos] == '>')
            {
                nextCombinator = Combinator.Child;
                pos++;
                while (pos < len && char.IsWhiteSpace(selector[pos]))
                {
                    pos++;
                }

                if (pos >= len)
                {
                    break;
                }
            }

            var tokenStart = pos;
            var inBracket = false;
            var quote = '\0';
            while (pos < len)
            {
                var ch = selector[pos];
                if (quote != '\0')
                {
                    if (ch == quote)
                    {
                        quote = '\0';
                    }

                    pos++;
                    continue;
                }

                if (ch is '"' or '\'')
                {
                    quote = ch;
                    pos++;
                    continue;
                }

                if (ch == '[')
                {
                    inBracket = true;
                    pos++;
                    continue;
                }

                if (ch == ']')
                {
                    inBracket = false;
                    pos++;
                    continue;
                }

                if (!inBracket && (char.IsWhiteSpace(ch) || ch == '>'))
                {
                    break;
                }

                pos++;
            }

            var compound = selector[tokenStart..pos];
            if (compound.Length > 0 && TryParseCompound(compound, nextCombinator, out var step))
            {
                steps.Add(step);
            }

            nextCombinator = Combinator.Descendant;
        }

        return steps;
    }

    private static bool TryParseCompound(string compound, Combinator combinator, out SelectorStep step)
    {
        string? tag = null;
        string? id = null;
        List<string>? classes = null;
        List<AttributeMatcher>? attrs = null;

        var i = 0;
        var len = compound.Length;

        if (i < len && compound[i] is not '#' and not '.' and not '[')
        {
            var start = i;
            while (i < len && compound[i] is not '#' and not '.' and not '[' and not ':')
            {
                i++;
            }

            var rawTag = compound[start..i].Trim();
            if (rawTag.Length > 0 && rawTag != "*")
            {
                tag = rawTag.ToLowerInvariant();
            }
        }

        while (i < len)
        {
            var ch = compound[i];
            if (ch == '#')
            {
                i++;
                var start = i;
                while (i < len && compound[i] is not '#' and not '.' and not '[' and not ':')
                {
                    i++;
                }

                if (i > start)
                {
                    id = compound[start..i];
                }
            }
            else if (ch == '.')
            {
                i++;
                var start = i;
                while (i < len && compound[i] is not '#' and not '.' and not '[' and not ':')
                {
                    i++;
                }

                if (i > start)
                {
                    classes ??= [];
                    classes.Add(compound[start..i]);
                }
            }
            else if (ch == '[')
            {
                i++;
                var closeIdx = FindClosingBracket(compound, i);
                var inner = closeIdx >= 0 ? compound[i..closeIdx] : compound[i..];
                i = closeIdx >= 0 ? closeIdx + 1 : len;

                if (TryParseAttributeMatcher(inner, out var matcher))
                {
                    attrs ??= [];
                    attrs.Add(matcher);
                }
            }
            else if (ch == ':')
            {
                // Skip pseudo-classes such as :first-child gracefully if present.
                i++;
                while (i < len && compound[i] is not '#' and not '.' and not '[')
                {
                    if (compound[i] == '(')
                    {
                        var closeParen = compound.IndexOf(')', i + 1);
                        i = closeParen >= 0 ? closeParen + 1 : len;
                        break;
                    }

                    i++;
                }
            }
            else
            {
                i++;
            }
        }

        step = new SelectorStep(combinator, tag, id, classes, attrs);
        return tag is not null || id is not null || classes is not null || attrs is not null || compound == "*";
    }

    private static int FindClosingBracket(string text, int start)
    {
        var quote = '\0';
        for (var i = start; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote != '\0')
            {
                if (ch == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (ch is '"' or '\'')
            {
                quote = ch;
            }
            else if (ch == ']')
            {
                return i;
            }
        }

        return -1;
    }

    private static bool TryParseAttributeMatcher(string expr, out AttributeMatcher matcher)
    {
        matcher = default;
        var trimmed = expr.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        var eqIdx = trimmed.IndexOf('=');
        if (eqIdx < 0)
        {
            matcher = new AttributeMatcher(trimmed, AttributeOp.Exists, string.Empty);
            return true;
        }

        var op = AttributeOp.Equals;
        var nameEnd = eqIdx;
        if (eqIdx > 0)
        {
            var prev = trimmed[eqIdx - 1];
            if (prev is '*' or '^' or '$' or '~' or '|')
            {
                nameEnd = eqIdx - 1;
                op = prev switch
                {
                    '*' => AttributeOp.Contains,
                    '^' => AttributeOp.StartsWith,
                    '$' => AttributeOp.EndsWith,
                    '~' => AttributeOp.ContainsWord,
                    '|' => AttributeOp.DashPrefix,
                    _ => AttributeOp.Equals,
                };
            }
        }

        var attrName = trimmed[..nameEnd].Trim();
        if (attrName.Length == 0)
        {
            return false;
        }

        var rawVal = trimmed[(eqIdx + 1)..].Trim();
        if (rawVal.Length >= 2 && ((rawVal[0] == '"' && rawVal[^1] == '"') || (rawVal[0] == '\'' && rawVal[^1] == '\'')))
        {
            rawVal = rawVal[1..^1];
        }

        matcher = new AttributeMatcher(attrName, op, rawVal);
        return true;
    }

    private static bool MatchesChain(HtmlElement element, List<SelectorStep> chain, HtmlElement? scope)
    {
        var lastIdx = chain.Count - 1;
        if (!MatchesStep(element, chain[lastIdx]))
        {
            return false;
        }

        var current = element;
        for (var i = lastIdx - 1; i >= 0; i--)
        {
            var requiredCombinator = chain[i + 1].Combinator;
            var targetStep = chain[i];

            if (requiredCombinator == Combinator.Child)
            {
                var parent = current.Parent;
                if (parent is null || parent.Tag == "#document" || parent == scope || !MatchesStep(parent, targetStep))
                {
                    return false;
                }

                current = parent;
            }
            else
            {
                var ancestor = current.Parent;
                var found = false;
                while (ancestor is not null && ancestor.Tag != "#document" && ancestor != scope)
                {
                    if (MatchesStep(ancestor, targetStep))
                    {
                        current = ancestor;
                        found = true;
                        break;
                    }

                    ancestor = ancestor.Parent;
                }

                if (!found)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool MatchesStep(HtmlElement el, SelectorStep step)
    {
        if (step.Tag is not null && el.Tag != step.Tag)
        {
            return false;
        }

        if (step.Id is not null && !string.Equals(el.Id, step.Id, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (step.Classes is not null)
        {
            foreach (var cls in step.Classes)
            {
                if (!el.HasClass(cls))
                {
                    return false;
                }
            }
        }

        if (step.Attributes is not null)
        {
            foreach (var attr in step.Attributes)
            {
                if (!MatchesAttribute(el, attr))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool MatchesAttribute(HtmlElement el, AttributeMatcher matcher)
    {
        if (!el.Attributes.TryGetValue(matcher.Name, out var actual))
        {
            return false;
        }

        return matcher.Op switch
        {
            AttributeOp.Exists => true,
            AttributeOp.Equals => string.Equals(actual, matcher.Value, StringComparison.OrdinalIgnoreCase),
            AttributeOp.Contains => actual.Contains(matcher.Value, StringComparison.OrdinalIgnoreCase),
            AttributeOp.StartsWith => actual.StartsWith(matcher.Value, StringComparison.OrdinalIgnoreCase),
            AttributeOp.EndsWith => actual.EndsWith(matcher.Value, StringComparison.OrdinalIgnoreCase),
            AttributeOp.ContainsWord => actual
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Any(w => w.Equals(matcher.Value, StringComparison.OrdinalIgnoreCase)),
            AttributeOp.DashPrefix => string.Equals(actual, matcher.Value, StringComparison.OrdinalIgnoreCase)
                || actual.StartsWith($"{matcher.Value}-", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private enum Combinator
    {
        Descendant,
        Child,
    }

    private enum AttributeOp
    {
        Exists,
        Equals,
        Contains,
        StartsWith,
        EndsWith,
        ContainsWord,
        DashPrefix,
    }

    private readonly record struct AttributeMatcher(string Name, AttributeOp Op, string Value);

    private sealed record SelectorStep(
        Combinator Combinator,
        string? Tag,
        string? Id,
        List<string>? Classes,
        List<AttributeMatcher>? Attributes);
}
