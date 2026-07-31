namespace RevSocksRelay.Protocol;

/// <summary>RFC 1928 / RFC 1929 sabitleri.</summary>
public static class Socks5
{
    public const byte Version = 0x05;

    public const byte AuthNone = 0x00;
    public const byte AuthUserPass = 0x02;
    public const byte AuthNoAcceptable = 0xFF;

    public const byte AuthSubVersion = 0x01;
    public const byte AuthStatusOk = 0x00;
    public const byte AuthStatusFail = 0x01;

    public const byte CmdConnect = 0x01;
    public const byte CmdBind = 0x02;
    public const byte CmdUdpAssociate = 0x03;

    public const byte AtypIPv4 = 0x01;
    public const byte AtypDomain = 0x03;
    public const byte AtypIPv6 = 0x04;

    public const byte RepSucceeded = 0x00;
    public const byte RepGeneralFailure = 0x01;
    public const byte RepNotAllowed = 0x02;
    public const byte RepNetworkUnreachable = 0x03;
    public const byte RepHostUnreachable = 0x04;
    public const byte RepConnectionRefused = 0x05;
    public const byte RepTtlExpired = 0x06;
    public const byte RepCommandNotSupported = 0x07;
    public const byte RepAddressTypeNotSupported = 0x08;
}
