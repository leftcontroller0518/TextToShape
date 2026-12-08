using System.Windows;

namespace TextToShape.Conversion;

internal sealed record LineShapePointModel(
    Point Anchor,
    Point? IncomingControl = null,
    Point? OutgoingControl = null)
{
    public bool HasBezierControl => IncomingControl.HasValue || OutgoingControl.HasValue;
}
