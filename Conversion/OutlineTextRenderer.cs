using System.Collections.Generic;
using System.Windows;
using SharpGen.Runtime;
using Vortice;
using Vortice.DCommon;
using Vortice.DirectWrite;

namespace TextToShape.Conversion;

/// <summary>
/// 1グリフ単位（または装飾線単位）のアウトライン輪郭群。
/// </summary>
internal sealed record GlyphContourGroup(IReadOnlyList<GlyphContour> Contours);

/// <summary>
/// IDWriteTextLayout.Draw から各グリフの正確な配置座標とアウトラインを取得する TextRendererBase 実装。
/// </summary>
internal sealed class OutlineTextRenderer : TextRendererBase
{
    private readonly List<GlyphContourGroup> _groups = new();

    public IReadOnlyList<GlyphContourGroup> Groups => _groups;

    public override void DrawGlyphRun(
        nint clientDrawingContext,
        float baselineOriginX,
        float baselineOriginY,
        MeasuringMode measuringMode,
        GlyphRun glyphRun,
        GlyphRunDescription glyphRunDescription,
        IUnknown clientDrawingEffect)
    {
        if (glyphRun.FontFace == null || glyphRun.Indices == null || glyphRun.Indices.Length == 0)
        {
            return;
        }

        bool isSideways = glyphRun.IsSideways;
        bool isRtl = (glyphRun.BidiLevel & 1) != 0;
        float rtlSign = isRtl ? -1f : 1f;

        float curX = baselineOriginX;
        float curY = baselineOriginY;

        ushort[] indices = glyphRun.Indices;
        float[]? advances = glyphRun.Advances;
        GlyphOffset[]? offsets = glyphRun.Offsets;

        var singleIndex = new ushort[1];
        for (int i = 0; i < indices.Length; i++)
        {
            float advance = advances != null && i < advances.Length ? advances[i] : 0f;
            float advOffset = offsets != null && i < offsets.Length ? offsets[i].AdvanceOffset : 0f;
            float ascOffset = offsets != null && i < offsets.Length ? offsets[i].AscenderOffset : 0f;

            float gx = isSideways ? curX + ascOffset : curX + (rtlSign * advOffset);
            float gy = isSideways ? curY + advOffset : curY - ascOffset;

            singleIndex[0] = indices[i];

            using var sink = new OutlineGeometrySink(gx, gy);
            glyphRun.FontFace.GetGlyphRunOutline(
                glyphRun.FontEmSize,
                singleIndex,
                Array.Empty<float>(),
                Array.Empty<GlyphOffset>(),
                isSideways,
                isRtl,
                sink);

            if (sink.Contours.Count > 0)
            {
                _groups.Add(new GlyphContourGroup(sink.Contours));
            }

            if (isSideways)
            {
                curY += advance;
            }
            else
            {
                curX += rtlSign * advance;
            }
        }
    }

    public override void DrawUnderline(
        nint clientDrawingContext,
        float baselineOriginX,
        float baselineOriginY,
        ref Underline underline,
        IUnknown clientDrawingEffect)
    {
        AddRectContour(
            baselineOriginX,
            baselineOriginY + underline.Offset,
            underline.Width,
            underline.Thickness);
    }

    public override void DrawStrikethrough(
        nint clientDrawingContext,
        float baselineOriginX,
        float baselineOriginY,
        ref Strikethrough strikethrough,
        IUnknown clientDrawingEffect)
    {
        AddRectContour(
            baselineOriginX,
            baselineOriginY + strikethrough.Offset,
            strikethrough.Width,
            strikethrough.Thickness);
    }

    private void AddRectContour(float x, float y, float width, float height)
    {
        if (width <= 0f || height <= 0f)
        {
            return;
        }

        var points = new List<LineShapePointModel>(4)
        {
            new(new Point(x, y)),
            new(new Point(x + width, y)),
            new(new Point(x + width, y + height)),
            new(new Point(x, y + height))
        };
        _groups.Add(new GlyphContourGroup(new[] { new GlyphContour(points, IsClosed: true) }));
    }
}
