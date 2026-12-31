using YamlDotNet.RepresentationModel;

namespace TNagy.PipelineRunner.Providers.Yaml;

/// <summary>Null-safe helpers for navigating YamlDotNet node trees.</summary>
public static class YamlNodes
{
    public static YamlMappingNode? TryParseRoot(string content)
    {
        try
        {
            return ParseRoot(content);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static YamlMappingNode ParseRoot(string content)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(content));
        return stream.Documents.Count > 0 && stream.Documents[0].RootNode is YamlMappingNode root
            ? root
            : throw new FormatException("The pipeline definition must be a YAML mapping.");
    }

    public static YamlNode? Get(this YamlMappingNode? map, string key)
    {
        if (map is null) return null;
        foreach (var (k, v) in map.Children)
        {
            if (k is YamlScalarNode scalar && string.Equals(scalar.Value, key, StringComparison.OrdinalIgnoreCase))
                return v;
        }
        return null;
    }

    public static bool Has(this YamlMappingNode? map, string key) => map.Get(key) is not null;

    public static YamlMappingNode? Map(this YamlNode? node) => node as YamlMappingNode;

    public static IEnumerable<YamlNode> Items(this YamlNode? node) =>
        node is YamlSequenceNode sequence ? sequence.Children : Enumerable.Empty<YamlNode>();

    public static string? Scalar(this YamlNode? node) => (node as YamlScalarNode)?.Value;

    public static string? Str(this YamlMappingNode? map, string key) => map.Get(key).Scalar();

    public static IEnumerable<KeyValuePair<string, YamlNode>> Entries(this YamlMappingNode? map)
    {
        if (map is null) yield break;
        foreach (var (key, value) in map.Children)
        {
            if (key.Scalar() is { } name)
                yield return new KeyValuePair<string, YamlNode>(name, value);
        }
    }

    /// <summary>Reads a scalar or a sequence of scalars.</summary>
    public static List<string> ReadStrings(this YamlNode? node)
    {
        var result = new List<string>();
        if (node is YamlScalarNode scalar)
        {
            if (scalar.Value is not null) result.Add(scalar.Value);
        }
        else
        {
            foreach (var item in node.Items())
            {
                if (item.Scalar() is { } value) result.Add(value);
            }
        }
        return result;
    }

    /// <summary>Copies every scalar-valued entry of a mapping into the target dictionary.</summary>
    public static void CopyStringPairs(this YamlNode? node, IDictionary<string, string> target)
    {
        if (node is not YamlMappingNode map) return;
        foreach (var (key, value) in map.Children)
        {
            if (key.Scalar() is { } name && value.Scalar() is { } text)
                target[name] = text;
        }
    }
}
