using System.Collections.Generic;

namespace WonderBuild.Presentation.Common;

public abstract record DecoratorPrimitive;

public sealed record CirclePrimitive(double CenterX, double CenterY, double Radius) : DecoratorPrimitive;

public sealed record LinePrimitive(double X1, double Y1, double X2, double Y2) : DecoratorPrimitive;

public sealed record PolygonPrimitive(IReadOnlyList<(double X, double Y)> Points, bool IsClosed) : DecoratorPrimitive;

public sealed record DecoratorCanvasModel(IReadOnlyList<DecoratorPrimitive> Primitives);