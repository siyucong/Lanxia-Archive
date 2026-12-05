using System.Windows.Markup;
using DeepArc.Core.Localization;

namespace DeepArc.App;

[MarkupExtensionReturnType(typeof(string))]
public sealed class LocalizedExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => TextCatalog.T(key);
}
