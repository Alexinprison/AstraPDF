using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AstraPDF.Core;

namespace AstraPDF
{
    internal static class Lang
    {
        private sealed class Translation
        {
            public string English, Chinese;
            public string Current => T(English, Chinese);
        }

        private sealed class StaticLabel
        {
            public DependencyObject Element;
            public DependencyProperty Property;
            public Translation Value;
        }

        private static readonly Dictionary<string, Translation> translations = new Dictionary<string, Translation>(StringComparer.Ordinal);
        private static readonly ConditionalWeakTable<DependencyObject, List<StaticLabel>> windows = new ConditionalWeakTable<DependencyObject, List<StaticLabel>>();
        internal static bool Chinese { get; private set; }

        private static string SettingsPath => Path.Combine(Environment.GetEnvironmentVariable("ASTRAPDF_SETTINGS_DIR") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AstraPDF"), "language.txt");

        static Lang()
        {
            MainStrings.Register();
            DialogStrings.Register();
            try { Chinese = File.Exists(SettingsPath) && File.ReadAllText(SettingsPath).Trim() == "zh-CN"; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static string T(string english, string chinese) => Chinese ? chinese : english;

        internal static void SetChinese(bool chinese)
        {
            if (chinese == Chinese) return;
            string path = SettingsPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            DocumentSession.WriteAtomic(path, Encoding.UTF8.GetBytes(chinese ? "zh-CN" : "en-US"));
            Chinese = chinese;
        }

        internal static void Add(string english, string chinese)
        {
            var value = new Translation { English = english, Chinese = chinese };
            translations[chinese] = translations[english] = value;
        }

        // Record literal XAML properties once before the window displays any document.
        // Bindings and values entered later (including file names and comments) belong to the user.
        internal static void Apply(DependencyObject root)
        {
            var labels = windows.GetValue(root, element =>
            {
                var result = new List<StaticLabel>();
                Collect(element, result);
                return result;
            });
            foreach (var label in labels) label.Element.SetCurrentValue(label.Property, label.Value.Current);
        }

        private static void Collect(DependencyObject element, List<StaticLabel> labels)
        {
            var locals = element.GetLocalValueEnumerator();
            while (locals.MoveNext())
            {
                var property = locals.Current.Property;
                if (property != ContentControl.ContentProperty && property != TextBlock.TextProperty &&
                    property != Window.TitleProperty && property != FrameworkElement.ToolTipProperty &&
                    property != AutomationProperties.NameProperty) continue;
                if (locals.Current.Value is string value && translations.TryGetValue(value, out var translation))
                    labels.Add(new StaticLabel { Element = element, Property = property, Value = translation });
            }
            foreach (var child in LogicalTreeHelper.GetChildren(element))
                if (child is DependencyObject node) Collect(node, labels);
        }
    }
}
