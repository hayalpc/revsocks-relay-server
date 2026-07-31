namespace RevSocksRelay.Protocol;

/// <summary>
/// Agent ile main server arasindaki kontrol mesajlarinin tipleri.
/// Bir baglantinin ilk frame'i onun rolunu belirler: HelloControl -> kalici kontrol
/// kanali, HelloWorker -> havuzda bekleyen veri kanali.
/// </summary>
public enum FrameType : byte
{
    HelloControl = 0x01,
    HelloWorker = 0x02,

    Accepted = 0x10,
    Rejected = 0x11,

    Ping = 0x20,
    Pong = 0x21,

    /// <summary>Havuz tukendi, agent yeni worker baglantilari acsin.</summary>
    Spawn = 0x30,

    /// <summary>Worker kanalindan agent'a is atamasi.</summary>
    Task = 0x40,
    TaskOk = 0x41,
    TaskFail = 0x42,
}
