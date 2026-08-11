namespace RevSocksRelay.Protocol;

/// <summary>
/// Types of control messages between the agent and the main server.
/// A connection's first frame determines its role: HelloControl -> persistent control
/// channel, HelloWorker -> data channel waiting in the pool.
/// </summary>
public enum FrameType : byte
{
    HelloControl = 0x01,
    HelloWorker = 0x02,

    Accepted = 0x10,
    Rejected = 0x11,

    Ping = 0x20,
    Pong = 0x21,

    /// <summary>The pool is exhausted; the agent should open new worker connections.</summary>
    Spawn = 0x30,

    /// <summary>Work assignment from the worker channel to the agent.</summary>
    Task = 0x40,
    TaskOk = 0x41,
    TaskFail = 0x42,
}
