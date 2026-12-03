using System.Buffers;
using System.Text;
using System.Text.Json;

namespace LeafMarkdown;

// Builds the JSON messages posted to the page, without reflection-based serialization
// (which would add to startup time).
internal sealed class JsonMessage
{
    private readonly ArrayBufferWriter<byte> _buffer = new();
    private readonly Utf8JsonWriter _writer;

    public JsonMessage(string type)
    {
        _writer = new Utf8JsonWriter(_buffer);
        _writer.WriteStartObject();
        _writer.WriteString("type", type);
    }

    public JsonMessage Str(string name, string? value)
    {
        if (value == null) _writer.WriteNull(name);
        else _writer.WriteString(name, value);
        return this;
    }

    public JsonMessage Bool(string name, bool value) { _writer.WriteBoolean(name, value); return this; }

    public JsonMessage Num(string name, long value) { _writer.WriteNumber(name, value); return this; }

    // A value that is already JSON (e.g. the stored UI settings), or null when it's missing or invalid.
    public JsonMessage Raw(string name, string? json)
    {
        _writer.WritePropertyName(name);
        if (json != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                doc.RootElement.WriteTo(_writer);
                return this;
            }
            catch (JsonException) { }
        }
        _writer.WriteNullValue();
        return this;
    }

    public JsonMessage Array<T>(string name, IEnumerable<T> items, Action<Utf8JsonWriter, T> write)
    {
        _writer.WriteStartArray(name);
        foreach (var item in items) write(_writer, item);
        _writer.WriteEndArray();
        return this;
    }

    public override string ToString()
    {
        _writer.WriteEndObject();
        _writer.Flush();
        return Encoding.UTF8.GetString(_buffer.WrittenSpan);
    }
}
