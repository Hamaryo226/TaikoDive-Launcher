namespace TaikoDiveLauncher.Models;

internal sealed record HomeBanner(string Label, string Value)
{
    internal static readonly HomeBanner[] Styles =
    [
        new("オーシャン · シアン", "Ocean"),
        new("オーロラ · バイオレット", "Violet"),
        new("サンセット · コーラル", "Sunset"),
        new("フォレスト · エメラルド", "Emerald"),
        new("サクラ · ピンク", "Sakura"),
        new("琥珀 · アンバー", "Amber"),
    ];

    internal string AssetName => Value == "Ocean" ? "HeroGradient" : $"HeroGradient{Value}";

    internal static HomeBanner Resolve(string? value) =>
        Array.Find(Styles, style => style.Value == value) ?? Styles[0];
}
