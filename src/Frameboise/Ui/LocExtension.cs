using System;
using System.Windows.Markup;
using Frameboise.Core;

namespace Frameboise.Ui
{
    /// <summary>XAML: <c>Text="{fb:Loc Home.Title}"</c>.</summary>
    [MarkupExtensionReturnType(typeof(string))]
    public sealed class LocExtension : MarkupExtension
    {
        public LocExtension()
        {
        }

        public LocExtension(string key)
        {
            Key = key;
        }

        [ConstructorArgument("key")]
        public string Key { get; set; }

        public override object ProvideValue(IServiceProvider serviceProvider) => Strings.Get(Key);
    }
}
