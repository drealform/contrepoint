using System;

namespace WonderBuild.Core.History;

[Flags]
public enum TaskDirtyFlags
{
    None = 0,
    TaskRecord = 1 << 0,
    GraphSnapshot = 1 << 1,
    SessionTotals = 1 << 4
}