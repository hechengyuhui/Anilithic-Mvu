namespace Anilithic.Mvu.Diagnostics;

/// <summary>运行时故障所属阶段。</summary>
public enum FaultStage
{
    /// <summary>纯 Update 执行失败。</summary>
    Update,

    /// <summary>状态订阅通知失败。</summary>
    Notification,

    /// <summary>Effect 接纳或执行失败。</summary>
    Effect,

    /// <summary>Effect 终态消息映射失败。</summary>
    EffectMapping,

    /// <summary>消息调度失败。</summary>
    Dispatch,

    /// <summary>诊断通道自身失败。</summary>
    Diagnostics,

    /// <summary>界面绑定失败。</summary>
    Binding,

    /// <summary>集合投影失败。</summary>
    Collections,

    /// <summary>局部恢复失败。</summary>
    Recovery,

    /// <summary>停止过程失败。</summary>
    Stop
}
