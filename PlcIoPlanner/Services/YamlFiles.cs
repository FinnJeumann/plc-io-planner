using System.IO;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace PlcIoPlanner.Services;

/// <summary>Result of reading a file: the object (if it could be read at all) plus any problems found.</summary>
public class LoadResult<T> where T : class
{
    public T? Value { get; init; }
    public List<Problem> Problems { get; init; } = [];
    public bool HasErrors => Problems.Any(p => p.Severity == Severity.Error);
}

/// <summary>
/// All YAML reading/writing goes through here, so every file is formatted the same way
/// (camelCase keys, empty/null values left out) and diffs in Git stay small.
/// </summary>
public static class YamlFiles
{
    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull | DefaultValuesHandling.OmitEmptyCollections)
        .DisableAliases()
        .Build();

    // Strict: unknown keys are an error (with a line number) rather than silently ignored.
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .Build();

    public static string ToYaml(object value) => Serializer.Serialize(value);

    /// <summary>Parses YAML text. Never throws: syntax and structure errors come back as problems with line numbers.</summary>
    public static LoadResult<T> FromYaml<T>(string text, string what) where T : class
    {
        try
        {
            var value = Deserializer.Deserialize<T>(text);
            if (value == null)
                return new LoadResult<T> { Problems = [Problem.Error($"The {what} is empty.")] };
            return new LoadResult<T> { Value = value };
        }
        catch (YamlException ex)
        {
            return new LoadResult<T> { Problems = [Problem.Error(DescribeYamlError(ex))] };
        }
    }

    private static string DescribeYamlError(YamlException ex)
    {
        // YamlDotNet wraps the useful message in InnerException for structure errors.
        var msg = ex.InnerException?.Message ?? ex.Message;
        // Its messages often repeat the position; keep ours, which is 1-based and readable.
        var idx = msg.IndexOf("): ", StringComparison.Ordinal);
        if (msg.StartsWith('(') && idx > 0) msg = msg[(idx + 3)..];
        return $"Line {ex.Start.Line}, column {ex.Start.Column}: {msg}";
    }

    /// <summary>Deep copy by round-tripping through YAML. Used when embedding a library definition in a project.</summary>
    public static T Clone<T>(T value) where T : class =>
        Deserializer.Deserialize<T>(Serializer.Serialize(value))!;

    /// <summary>
    /// Safe save: write to a temp file, then swap it in, keeping the previous file as .bak.
    /// If anything fails part-way, the original file is untouched.
    /// </summary>
    public static void WriteAtomic(string path, string text)
    {
        var full = Path.GetFullPath(path);
        // Unique temp name: two people saving the same shared file must not write into the same temp file.
        var tmp = $"{full}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            if (File.Exists(full))
                File.Replace(tmp, full, full + ".bak");
            else
                File.Move(tmp, full);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
