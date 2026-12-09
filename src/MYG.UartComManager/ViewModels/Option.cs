namespace MYG.UartComManager.ViewModels;

/// <summary>Açılır listelerde değer + Türkçe etiket.</summary>
public sealed record Option<T>(T Value, string Label)
{
    public override string ToString() => Label;
}
