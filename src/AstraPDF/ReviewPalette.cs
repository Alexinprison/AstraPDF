using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AstraPDF.Core;
using static AstraPDF.Lang;

namespace AstraPDF
{
    public partial class DocumentView
    {
        private ReviewTool tool = ReviewTool.Highlight;
        private Dictionary<RadioButton, ReviewTool> reviewChoices;
        private readonly Dictionary<ReviewTool, ReviewStyle> styles = new Dictionary<ReviewTool, ReviewStyle>();
        private bool updatingStyle;
        private bool MarkingText => tool >= ReviewTool.Highlight && tool <= ReviewTool.Strikeout;
        private ReviewStyle CurrentStyle => styles[tool];

        private static readonly (Color Color, string English, string Chinese)[] palette =
        {
            (Color.FromRgb(255, 213, 46), "Yellow", "黄色"),
            (Color.FromRgb(237, 122, 32), "Orange", "橙色"),
            (Color.FromRgb(213, 48, 63), "Red", "红色"),
            (Color.FromRgb(20, 143, 102), "Green", "绿色"),
            (Color.FromRgb(28, 97, 193), "Blue", "蓝色"),
            (Color.FromRgb(139, 71, 195), "Purple", "紫色"),
            (Color.FromRgb(28, 33, 37), "Black", "黑色")
        };

        private void SetupReview()
        {
            reviewChoices = new Dictionary<RadioButton, ReviewTool>
            {
                [HighlightTool] = ReviewTool.Highlight, [UnderlineTool] = ReviewTool.Underline,
                [SquigglyTool] = ReviewTool.Squiggly, [StrikeoutTool] = ReviewTool.Strikeout,
                [InkTool] = ReviewTool.Ink, [EraserTool] = ReviewTool.Eraser,
                [LineTool] = ReviewTool.Line, [ArrowTool] = ReviewTool.Arrow,
                [RectangleTool] = ReviewTool.Rectangle, [EllipseTool] = ReviewTool.Ellipse,
                [NoteTool] = ReviewTool.Note, [TextBoxTool] = ReviewTool.TextBox
            };
            foreach (var kind in reviewChoices.Values)
                styles[kind] = new ReviewStyle(palette[2].Color, 2);
            styles[ReviewTool.Highlight] = new ReviewStyle(palette[0].Color);
            styles[ReviewTool.Note] = new ReviewStyle(palette[3].Color);
            styles[ReviewTool.Ink] = new ReviewStyle(palette[4].Color, 2);
            styles[ReviewTool.Eraser] = new ReviewStyle(palette[6].Color, 7);
            styles[ReviewTool.TextBox] = new ReviewStyle(palette[6].Color, 14);
            foreach (var kind in new[] { ReviewTool.Underline, ReviewTool.Strikeout, ReviewTool.Squiggly })
                styles[kind] = new ReviewStyle(palette[2].Color, 1);

            foreach (var swatch in palette)
            {
                var color = new RadioButton
                {
                    Style = (Style)FindResource("Swatch"),
                    Background = new SolidColorBrush(swatch.Color)
                };
                color.Checked += (s, e) =>
                {
                    if (!updatingStyle) styles[tool] = new ReviewStyle(swatch.Color, CurrentStyle.Width);
                };
                ReviewColors.Children.Add(color);
            }
        }

        private void ReviewToolChanged(object sender, RoutedEventArgs e)
        {
            if (reviewChoices == null) return;
            if (Overlay.IsMouseCaptured) Overlay.ReleaseMouseCapture();
            tool = reviewChoices[(RadioButton)sender];
            ReviewPanel.ScrollToTop();
            if (IsLoaded) UpdateModes();
        }

        private void ChooseReviewTool(object sender, RoutedEventArgs e)
        {
            OpenModeMenu(ReviewMode);
            ModeMenu.UpdateLayout();
            ActiveChoice().Focus();
        }

        private RadioButton ActiveChoice() => reviewChoices.First(pair => pair.Value == tool).Key;

        private void ToggleEraser(object sender, RoutedEventArgs e)
        {
            (tool == ReviewTool.Eraser ? InkTool : EraserTool).IsChecked = true;
            CloseModeMenu();
            Scroller.Focus();
        }

        private void ReviewSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (updatingStyle || reviewChoices == null) return;
            styles[tool] = new ReviewStyle(CurrentStyle.Color, e.NewValue);
            UpdateSizeLabel();
        }

        private void UpdateSizeLabel()
        {
            SizeLabel.Text = CurrentStyle.Width.ToString("0.#") + (tool == ReviewTool.Eraser ? " px" : " pt");
            SizeSlider.ToolTip = AutomationProperties.GetName(SizeSlider) + " · " + SizeLabel.Text;
        }

        private void UpdateReviewStyle()
        {
            bool enabled = !immersive && ReviewMode.IsChecked == true;
            ReviewStylePanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (!enabled) return;
            updatingStyle = true;
            try
            {
                bool eraser = tool == ReviewTool.Eraser, text = tool == ReviewTool.TextBox;
                ActiveToolName.Text = (string)ActiveChoice().Content;
                ActiveTool.ToolTip = ReviewMode.ToolTip;
                AutomationProperties.SetName(ActiveTool, ActiveToolName.Text);
                QuickEraser.ToolTip = eraser ? T("Switch to pen (P)", "切换到画笔 (P)") : T("Switch to eraser (E)", "切换到橡皮擦 (E)");
                QuickEraserIcon.Data = Geometry.Parse((string)(eraser ? InkTool : EraserTool).Tag);
                AutomationProperties.SetName(QuickEraser, (string)QuickEraser.ToolTip);
                ReviewColors.Visibility = eraser ? Visibility.Collapsed : Visibility.Visible;
                for (int i = 0; i < palette.Length; ++i)
                {
                    var choice = (RadioButton)ReviewColors.Children[i];
                    choice.IsChecked = palette[i].Color == CurrentStyle.Color;
                    choice.ToolTip = T(palette[i].English, palette[i].Chinese);
                    AutomationProperties.SetName(choice, (string)choice.ToolTip);
                }
                ReviewSize.Visibility = tool == ReviewTool.Note || tool == ReviewTool.Highlight ? Visibility.Collapsed : Visibility.Visible;
                SizeSlider.Minimum = text ? 8 : eraser ? 3 : 0.5;
                SizeSlider.Maximum = text ? 36 : eraser ? 20 : MarkingText ? 3 : 8;
                SizeSlider.SmallChange = SizeSlider.TickFrequency = text || eraser ? 1 : 0.5;
                SizeSlider.Value = CurrentStyle.Width;
                AutomationProperties.SetName(SizeSlider, text ? T("Font size", "字号") :
                    eraser ? T("Eraser radius", "橡皮擦半径") : T("Stroke width", "线宽"));
                UpdateSizeLabel();
            }
            finally { updatingStyle = false; }
        }

        private static string ToolInstruction(ReviewTool choice)
        {
            switch (choice)
            {
                case ReviewTool.Highlight: return T("Drag across text to highlight it.", "拖选文字添加高亮。");
                case ReviewTool.Underline: return T("Drag across text to underline it.", "拖选文字添加下划线。");
                case ReviewTool.Strikeout: return T("Drag across text to strike it out.", "拖选文字添加删除线。");
                case ReviewTool.Squiggly: return T("Drag across text to add a wavy underline.", "拖选文字添加波浪线。");
                case ReviewTool.Note: return T("Click the page to place a note.", "单击页面放置便笺。");
                case ReviewTool.TextBox: return T("Click the page to add visible text.", "单击页面添加可见文字。");
                case ReviewTool.Ink: return T("Drag to draw or tap to add a dot. P selects the pen.", "按住拖动书写，单击画点。按 P 切换到画笔。");
                case ReviewTool.Eraser: return T("Drag over ink to erase whole strokes. E selects the eraser.", "划过手写笔迹，擦除整笔。按 E 切换到橡皮擦。");
                case ReviewTool.Arrow: return T("Drag from the tail to the arrowhead.", "从箭尾向箭头拖动。");
                default: return T("Drag on the page to draw the shape.", "在页面上拖动绘制图形。");
            }
        }
    }
}
