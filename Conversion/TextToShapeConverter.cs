using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows;
using HarmonyLib;
using Vortice.DirectWrite;
using YukkuriMovieMaker.Plugin;
using YukkuriMovieMaker.Project;
using YukkuriMovieMaker.Project.Items;
using YukkuriMovieMaker.Settings;
using YukkuriMovieMaker.UndoRedo;
using YukkuriMovieMaker.ViewModels;
using DWriteFlowDirection = Vortice.DirectWrite.FlowDirection;
using DWriteFontStretch = Vortice.DirectWrite.FontStretch;
using DWriteFontStyle = Vortice.DirectWrite.FontStyle;
using DWriteFontWeight = Vortice.DirectWrite.FontWeight;
using DWriteTextAlignment = Vortice.DirectWrite.TextAlignment;

namespace TextToShape.Conversion;

/// <summary>
/// <see cref="TextItem"/> を DirectWrite でレイアウトしてアウトライン抽出し、
/// 図形アイテム「線」(<see cref="ShapeItem"/>) としてタイムラインへ追加する変換サービス。
/// </summary>
internal static class TextToShapeConverter
{
    private static readonly FieldInfo? TimelineField =
        AccessTools.Field(typeof(TimelineItemViewModel), "timeline");

    private static readonly FieldInfo? UndoRedoManagerField =
        AccessTools.Field(typeof(TimelineItemViewModel), "undoRedoManager");

    public static void Convert(TimelineItemViewModel viewModel)
    {
        if (viewModel.Item is not TextItem textItem)
        {
            return;
        }

        if (TimelineField?.GetValue(viewModel) is not Timeline timeline)
        {
            throw new InvalidOperationException("タイムラインを取得できませんでした。");
        }

        string rawText = textItem.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawText))
        {
            MessageBox.Show(
                "テキストが空のため、シェイプに変換できません。",
                "TextToShape",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        int fps = Math.Max(1, timeline.VideoInfo.FPS);
        int localFrame = Math.Clamp(timeline.CurrentFrame - textItem.Frame, 0, Math.Max(0, textItem.Length - 1));

        var groups = ExtractOutlines(textItem, localFrame, fps);
        var shapeItems = new List<IItem>();
        int layerOffset = 0;

        foreach (GlyphContourGroup group in groups)
        {
            var mergedContours = CompoundContourBuilder.BuildShapeContours(group.Contours);
            foreach (IReadOnlyList<LineShapePointModel> contour in mergedContours)
            {
                ShapeItem? shapeItem = YmmLineShapeFactory.CreateLineShapeItem(
                    contour,
                    textItem,
                    localFrame,
                    fps,
                    layerOffset);

                if (shapeItem != null)
                {
                    shapeItems.Add(shapeItem);
                    layerOffset++;
                }
            }
        }

        if (shapeItems.Count == 0)
        {
            MessageBox.Show(
                "変換可能な文字輪郭が見つかりませんでした。",
                "TextToShape",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        bool added = timeline.TryAddItems(
            shapeItems.ToArray(),
            textItem.Frame,
            textItem.Layer + 1,
            isItemSelectionEnabled: true);

        if (!added)
        {
            throw new InvalidOperationException("タイムラインに図形アイテムを追加できませんでした。");
        }

        var undoRedoManager = UndoRedoManagerField?.GetValue(viewModel) as UndoRedoManager;
        undoRedoManager?.Record();
    }

    private static IReadOnlyList<GlyphContourGroup> ExtractOutlines(TextItem item, int localFrame, int fps)
    {
        string text = item.Text ?? string.Empty;
        string fixedText = text.Replace("\r\n", "\u200b\r\n") + "\u200b";

        double fontSize = Math.Max(1.0, item.FontSize.GetValue(localFrame, item.Length, fps));
        double lineHeight = item.LineHeight2.GetValue(localFrame, item.Length, fps);
        double letterSpacing = item.LetterSpacing2.GetValue(localFrame, item.Length, fps);
        double maxWidth = item.MaxWidth.GetValue(localFrame, item.Length, fps);

        YukkuriMovieMaker.Settings.Font resolvedFont = ResolveFont(item.Font);
        string fontFamilyName = string.IsNullOrEmpty(resolvedFont.CanonicalFontName)
            ? item.Font
            : resolvedFont.CanonicalFontName;

        var fontWeight = (DWriteFontWeight)((item.Bold && resolvedFont.CanonicalFontWeight < YukkuriMovieMaker.Settings.FontWeight.Bold)
            ? YukkuriMovieMaker.Settings.FontWeight.Bold
            : resolvedFont.CanonicalFontWeight);
        var fontStyle = (DWriteFontStyle)(item.Italic
            ? YukkuriMovieMaker.Settings.FontStyle.Italic
            : resolvedFont.CanonicalFontStyle);
        var fontStretch = (DWriteFontStretch)resolvedFont.CanonicalFontStretch;

        using IDWriteFactory factory = DWrite.DWriteCreateFactory<IDWriteFactory>();
        using IDWriteTextFormat textFormat = CreateTextFormat(
            factory,
            fontFamilyName,
            fontWeight,
            fontStyle,
            fontStretch,
            (float)fontSize,
            item.BasePoint);

        using IDWriteTextLayout textLayout = CreateTextLayout(
            factory,
            textFormat,
            fixedText,
            item.WordWrap,
            maxWidth,
            lineHeight,
            letterSpacing);

        // 下線・取り消し線フラグをレイアウト範囲へ適用
        var fullRange = new TextRange(0, fixedText.Length);
        if (item.Underline)
        {
            textLayout.SetUnderline(true, fullRange);
        }
        if (item.Strikethrough)
        {
            textLayout.SetStrikethrough(true, fullRange);
        }

        PointF position = CalculateDrawingPosition(textLayout, textFormat, lineHeight);

        using var renderer = new OutlineTextRenderer();
        textLayout.Draw(IntPtr.Zero, renderer, position.X, position.Y);
        return renderer.Groups;
    }

    private static YukkuriMovieMaker.Settings.Font ResolveFont(string fontName)
    {
        if (SettingsBase<FontSettings>.Default == null)
        {
            return new YukkuriMovieMaker.Settings.Font();
        }

        return SettingsBase<FontSettings>.Default.SystemFonts
            .Concat(SettingsBase<FontSettings>.Default.CustomFonts)
            .FirstOrDefault(f => f.FontName == fontName)
            ?? new YukkuriMovieMaker.Settings.Font();
    }

    private static IDWriteTextFormat CreateTextFormat(
        IDWriteFactory factory,
        string fontFamilyName,
        DWriteFontWeight weight,
        DWriteFontStyle style,
        DWriteFontStretch stretch,
        float fontSize,
        BasePoint basePoint)
    {
        IDWriteTextFormat format = factory.CreateTextFormat(
            fontFamilyName,
            weight,
            style,
            stretch,
            fontSize);

        format.WordWrapping = WordWrapping.NoWrap;

        if ((uint)basePoint <= 8u)
        {
            format.ReadingDirection = ReadingDirection.LeftToRight;
            format.FlowDirection = DWriteFlowDirection.TopToBottom;
        }
        else
        {
            format.ReadingDirection = ReadingDirection.TopToBottom;
            format.FlowDirection = DWriteFlowDirection.RightToLeft;
        }

        format.TextAlignment = basePoint switch
        {
            BasePoint.LeftTop or BasePoint.LeftCenter or BasePoint.LeftBottom
                or BasePoint.VTopRight or BasePoint.VTopCenter or BasePoint.VTopLeft => DWriteTextAlignment.Leading,
            BasePoint.CenterTop or BasePoint.CenterCenter or BasePoint.CenterBottom
                or BasePoint.VCenterRight or BasePoint.VCenterCenter or BasePoint.VCenterLeft => DWriteTextAlignment.Center,
            _ => DWriteTextAlignment.Trailing,
        };

        format.ParagraphAlignment = basePoint switch
        {
            BasePoint.LeftTop or BasePoint.CenterTop or BasePoint.RightTop
                or BasePoint.VTopRight or BasePoint.VCenterRight or BasePoint.VBottomRight => ParagraphAlignment.Near,
            BasePoint.LeftCenter or BasePoint.CenterCenter or BasePoint.RightCenter
                or BasePoint.VTopCenter or BasePoint.VCenterCenter or BasePoint.VBottomCenter => ParagraphAlignment.Center,
            _ => ParagraphAlignment.Far,
        };

        return format;
    }

    private static IDWriteTextLayout CreateTextLayout(
        IDWriteFactory factory,
        IDWriteTextFormat textFormat,
        string fixedText,
        WordWrap wordWrap,
        double maxWidth,
        double lineHeight,
        double letterSpacing)
    {
        IDWriteTextLayout layout = factory.CreateTextLayout(fixedText, textFormat, 0f, 0f);
        try
        {
            using IDWriteTextLayout3 layout3 = layout.QueryInterface<IDWriteTextLayout3>();
            layout3.WordWrapping = (WordWrapping)wordWrap;

            if (textFormat.ReadingDirection == ReadingDirection.TopToBottom)
            {
                layout3.MaxHeight = (float)maxWidth;
            }
            else
            {
                layout3.MaxWidth = (float)maxWidth;
            }

            ApplyLineSpacing(layout3, lineHeight);
            layout3.SetCharacterSpacing(0f, (float)letterSpacing, 0f, new TextRange(0, fixedText.Length));
            return layout;
        }
        catch
        {
            layout.Dispose();
            throw;
        }
    }

    private static void ApplyLineSpacing(IDWriteTextLayout3 layout3, double lineHeight)
    {
        float ratio = (float)lineHeight / 100f;
        layout3.SetLineSpacing(LineSpacingMethod.Proportional, ratio, ratio);
    }

    private static PointF CalculateDrawingPosition(
        IDWriteTextLayout layout,
        IDWriteTextFormat textFormat,
        double lineHeight)
    {
        using IDWriteTextLayout3 layout3 = layout.QueryInterface<IDWriteTextLayout3>();
        LineMetrics[] defaultMetrics;
        try
        {
            layout3.SetLineSpacing(LineSpacingMethod.Default, 0f, 0f);
            defaultMetrics = layout3.LineMetrics;
        }
        finally
        {
            ApplyLineSpacing(layout3, lineHeight);
        }

        LineMetrics[] currentMetrics = layout3.LineMetrics;
        float topDiff = currentMetrics[0].Baseline - defaultMetrics[0].Baseline;
        float bottomDiff = (currentMetrics[^1].Height - currentMetrics[^1].Baseline)
            - (defaultMetrics[^1].Height - defaultMetrics[^1].Baseline);

        float paragraphOffset = textFormat.ParagraphAlignment switch
        {
            ParagraphAlignment.Near => -topDiff,
            ParagraphAlignment.Center => (bottomDiff - topDiff) / 2f,
            _ => bottomDiff,
        };

        if (textFormat.ReadingDirection == ReadingDirection.LeftToRight)
        {
            float layoutWidth = layout3.Metrics.LayoutWidth;
            float x = textFormat.TextAlignment switch
            {
                DWriteTextAlignment.Leading => 0f,
                DWriteTextAlignment.Center => -layoutWidth / 2f,
                DWriteTextAlignment.Trailing => -layoutWidth,
                _ => 0f,
            };
            return new PointF(x, paragraphOffset);
        }
        else
        {
            float layoutHeight = layout3.Metrics.LayoutHeight;
            float y = textFormat.TextAlignment switch
            {
                DWriteTextAlignment.Leading => 0f,
                DWriteTextAlignment.Center => -layoutHeight / 2f,
                DWriteTextAlignment.Trailing => -layoutHeight,
                _ => 0f,
            };
            return new PointF(-paragraphOffset, y);
        }
    }
}
