using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using KTISV.Services;

namespace KTISV.Localizing
{
    /// <summary>
    /// XAML 用法:<c>Text="{l:Tr '麥克風'}"</c>。回傳的是綁定而不是字串,
    /// 切換語言時畫面上的字會直接換掉,不必重開視窗。
    /// </summary>
    public sealed class TrExtension : MarkupExtension
    {
        public TrExtension(string key) => Key = key;

        public string Key { get; }

        public override object ProvideValue(IServiceProvider serviceProvider) =>
            new ReflectionBinding(nameof(Entry.Value))
            {
                Source = Entry.For(Key),
                Mode = BindingMode.OneWay,
            };

        /// <summary>一個字串一份,所有用到它的控制項共用。</summary>
        public sealed class Entry : INotifyPropertyChanged
        {
            private static readonly Dictionary<string, Entry> Cache = [];

            static Entry() => Localization.LanguageChanged += () =>
            {
                foreach (var entry in Cache.Values)
                    entry.PropertyChanged?.Invoke(entry, new PropertyChangedEventArgs(nameof(Value)));
            };

            private readonly string _key;

            private Entry(string key) => _key = key;

            public string Value => Localization.T(_key);

            public event PropertyChangedEventHandler? PropertyChanged;

            public static Entry For(string key)
            {
                if (!Cache.TryGetValue(key, out var entry))
                    Cache[key] = entry = new Entry(key);
                return entry;
            }
        }
    }
}
