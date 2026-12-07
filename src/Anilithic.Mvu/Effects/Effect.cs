namespace Anilithic.Mvu;

/// <summary>
/// 等待运行并返回终态消息的副作用委托。闭包捕获本次操作所需的不可变输入与应用服务。
/// </summary>
/// <typeparam name="TMsg">封闭消息类型。</typeparam>
/// <param name="cancellationToken">本次操作的合作取消令牌。</param>
/// <returns>终态业务消息，由执行器通过预留位置入队。</returns>
public delegate Task<TMsg> Effect<TMsg>(CancellationToken cancellationToken);
