using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;

namespace KTISV.Controls
{
    /// <summary>
    /// 「?」按鈕:長段說明不直接攤在畫面上,按下才浮出來。
    /// <see cref="More"/> 是第二段,給需要兩段的地方用。
    /// </summary>
    public sealed class HelpButton : Button
    {
        public static readonly StyledProperty<string?> TextProperty =
            AvaloniaProperty.Register<HelpButton, string?>(nameof(Text));

        public static readonly StyledProperty<string?> MoreProperty =
            AvaloniaProperty.Register<HelpButton, string?>(nameof(More));

        public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
        public string? More { get => GetValue(MoreProperty); set => SetValue(MoreProperty, value); }

        protected override Type StyleKeyOverride => typeof(Button);

        public HelpButton()
        {
            Classes.Add("help");
            Content = "?";

            var panel = new StackPanel { Spacing = 8, MaxWidth = 320 };
            panel.Children.Add(Paragraph(TextProperty));
            var more = Paragraph(MoreProperty);
            more.Bind(IsVisibleProperty, this.GetObservable(MoreProperty, v => !string.IsNullOrEmpty(v)));
            panel.Children.Add(more);
            Flyout = new Flyout { Content = panel, Placement = PlacementMode.Bottom };
        }

        private TextBlock Paragraph(StyledProperty<string?> source)
        {
            var block = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 18 };
            block.Bind(TextBlock.TextProperty, this.GetObservable(source));
            return block;
        }
    }
}
