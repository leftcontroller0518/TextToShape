using System;
using System.Collections.Generic;
using System.Numerics;
using System.Windows;
using SharpGen.Runtime;
using Vortice.Direct2D1;

namespace TextToShape.Conversion;

internal sealed record GlyphContour(IReadOnlyList<LineShapePointModel> Points, bool IsClosed);

/// <summary>
/// DirectWrite の GetGlyphRunOutline から 3次ベジェ／直線の輪郭列を収集する ID2D1SimplifiedGeometrySink 実装。
/// </summary>
internal sealed class OutlineGeometrySink : CallbackBase, ID2D1SimplifiedGeometrySink
{
    private const double DuplicateTolerance = 1e-4;

    private readonly float _offsetX;
    private readonly float _offsetY;
    private readonly List<GlyphContour> _contours = new();
    private List<LineShapePointModel>? _currentPoints;

    public IReadOnlyList<GlyphContour> Contours => _contours;

    public OutlineGeometrySink(float offsetX, float offsetY)
    {
        _offsetX = offsetX;
        _offsetY = offsetY;
    }

    public void SetFillMode(FillMode fillMode)
    {
    }

    public void SetSegmentFlags(PathSegment vertexFlags)
    {
    }

    public void BeginFigure(Vector2 startPoint, FigureBegin figureBegin)
    {
        _currentPoints = new List<LineShapePointModel>
        {
            new(ToPoint(startPoint))
        };
    }

    public void AddLines(Vector2[] points)
    {
        if (_currentPoints == null || points == null)
        {
            return;
        }

        foreach (Vector2 p in points)
        {
            Point pt = ToPoint(p);
            if (_currentPoints.Count > 0 && IsNear(_currentPoints[^1].Anchor, pt))
            {
                continue;
            }
            _currentPoints.Add(new LineShapePointModel(pt));
        }
    }

    public void AddBeziers(BezierSegment[] beziers)
    {
        if (_currentPoints == null || beziers == null || _currentPoints.Count == 0)
        {
            return;
        }

        foreach (BezierSegment bezier in beziers)
        {
            Point c1 = ToPoint(bezier.Point1);
            Point c2 = ToPoint(bezier.Point2);
            Point end = ToPoint(bezier.Point3);

            int lastIdx = _currentPoints.Count - 1;
            Point start = _currentPoints[lastIdx].Anchor;

            if (IsNear(start, end) && IsNear(start, c1) && IsNear(start, c2))
            {
                continue;
            }

            _currentPoints[lastIdx] = _currentPoints[lastIdx] with { OutgoingControl = c1 };
            _currentPoints.Add(new LineShapePointModel(end, IncomingControl: c2));
        }
    }

    public void EndFigure(FigureEnd figureEnd)
    {
        if (_currentPoints == null)
        {
            return;
        }

        bool isClosed = figureEnd == FigureEnd.Closed;
        if (isClosed && _currentPoints.Count >= 2 && IsNear(_currentPoints[0].Anchor, _currentPoints[^1].Anchor))
        {
            LineShapePointModel closingPoint = _currentPoints[^1];
            _currentPoints.RemoveAt(_currentPoints.Count - 1);
            if (closingPoint.IncomingControl.HasValue)
            {
                _currentPoints[0] = _currentPoints[0] with { IncomingControl = closingPoint.IncomingControl };
            }
        }

        if (_currentPoints.Count >= 3)
        {
            _contours.Add(new GlyphContour(_currentPoints, isClosed));
        }

        _currentPoints = null;
    }

    public void Close()
    {
    }

    private Point ToPoint(Vector2 v)
    {
        return new Point(v.X + _offsetX, v.Y + _offsetY);
    }

    private static bool IsNear(Point a, Point b)
    {
        return Math.Abs(a.X - b.X) < DuplicateTolerance && Math.Abs(a.Y - b.Y) < DuplicateTolerance;
    }
}
