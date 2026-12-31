using System.Text.Json;

namespace Pop.Core;

public enum RingButtonShape { RoundedRectangle, Circle, Square }

/// 名称仅用于当前圆盘和它的「更多」，不修改插件、全局搜索或快捷键中的名称。
public sealed class RingAppearance
{
    public const int MaxNameLength = 24;
    private double scale = 1;
    public double Scale
    {
        get => scale;
        set => scale = double.IsFinite(value) ? Math.Clamp(value, 0.8, 1.6) : 1;
    }
    public RingButtonShape Shape { get; set; }
    public Dictionary<string, string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string Title(PopAction action) => Names.GetValueOrDefault(action.Id, action.Title);

    public void SetName(string id, string text)
    {
        var value = TextPreview.SingleLine(text, MaxNameLength);
        if (value.Length == 0) Names.Remove(id);
        else Names[id] = value;
    }

    public RingAppearance Copy()
    {
        var copy = new RingAppearance { Shape = Shape, Scale = Scale };
        foreach (var (id, name) in Names) copy.Names[id] = name;
        return copy;
    }

    internal static RingAppearance Read(JsonElement element)
    {
        var result = new RingAppearance();
        foreach (var property in element.EnumerateObject())
        {
            var value = property.Value;
            switch (property.Name.ToLowerInvariant())
            {
                case "scale" when value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var scale):
                    result.Scale = scale;
                    break;
                case "shape" when value.ValueKind == JsonValueKind.String &&
                        Enum.TryParse<RingButtonShape>(value.GetString(), true, out var shape) && Enum.IsDefined(shape):
                    result.Shape = shape;
                    break;
                case "names" when value.ValueKind == JsonValueKind.Object:
                    foreach (var name in value.EnumerateObject())
                        if (name.Name.Length > 0 && name.Value.ValueKind == JsonValueKind.String)
                            result.SetName(name.Name, name.Value.GetString()!);
                    break;
            }
        }
        return result;
    }
}
