using System.Globalization;
using System.Windows.Markup;

namespace YoloStudio;

internal enum UiLanguage { Windows, Chinese, English }

public static class L10n
{
    public static bool IsChinese { get; private set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";

    internal static void Initialize(UiLanguage preference)
    {
        IsChinese = preference switch
        {
            UiLanguage.Chinese => true,
            UiLanguage.English => false,
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh"
        };
    }

    public static string T(string zh, string en) => IsChinese ? zh : en;
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class TextExtension : MarkupExtension
{
    public string Zh { get; set; } = "";
    public string En { get; set; } = "";
    public override object ProvideValue(IServiceProvider serviceProvider) => L10n.T(Zh, En);
}
