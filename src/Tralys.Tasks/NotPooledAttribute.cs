namespace Tralys.Tasks;

/// <summary>Says an <c>async ValueTask</c> method or lambda leaves its state machine unpooled on purpose, for a cold path where pooling buys nothing. Under <c>TralysLoopThread</c>, TTSK0001 and TTSK0002 ask every other one to pool.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class NotPooledAttribute : Attribute;
