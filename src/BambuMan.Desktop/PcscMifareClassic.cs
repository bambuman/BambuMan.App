using PCSC;

namespace BambuMan.Desktop;

/// <summary>
/// MIFARE Classic access through a PC/SC contactless reader, using the PC/SC Part 3 storage-card pseudo-APDUs
/// (Get Data, Load Keys, General Authenticate, Read Binary). Every response's status word is checked: a
/// failed step throws <see cref="PcscMifareException"/> instead of handing back partial data.
/// </summary>
public class PcscMifareClassic(ICardReader reader, Action<string>? log = null)
{
    public const byte KeyTypeA = 0x60;

    private const int Success = 0x9000;

    /// <summary>
    /// Load Keys P1 (key structure) values to try. PC/SC Part 3 leaves the key store to the reader: ACR122U and most
    /// CCID readers take 0x00 (volatile reader memory), others (e.g. Identiv, HID Omnikey) only accept 0x20.
    /// Rejecting a Load Keys never reaches the card, so trying the next one is safe.
    /// </summary>
    private static readonly byte[] KeyStructures = [0x00, 0x20];

    private int keyStructureIndex;

    public byte[] GetUid()
    {
        var (data, sw) = Transmit("Get UID", [0xFF, 0xCA, 0x00, 0x00, 0x00]);

        if (sw != Success || data.Length < 4) throw new PcscMifareException($"Reader could not return the card UID (SW {sw:X4})");

        return data;
    }

    /// <summary>Authenticates the sector that holds <paramref name="block"/>. A failed authentication halts the card, so the read has to start over.</summary>
    public void Authenticate(int block, byte[] key, byte keyType = KeyTypeA)
    {
        LoadKey(key);

        var (_, sw) = Transmit("Authenticate", [0xFF, 0x86, 0x00, 0x00, 0x05, 0x01, 0x00, (byte)block, keyType, 0x00]);

        // Readers that predate General Authenticate only know the obsolete FF 88 form.
        if (IsUnsupported(sw)) (_, sw) = Transmit("Authenticate (legacy)", [0xFF, 0x88, 0x00, (byte)block, keyType, 0x00]);

        if (sw != Success) throw new PcscMifareException($"Authentication of block {block} failed (SW {sw:X4})");
    }

    public byte[] ReadBlock(int block)
    {
        var (data, sw) = Transmit("Read block", [0xFF, 0xB0, 0x00, (byte)block, 0x10]);

        if (sw != Success || data.Length != 16) throw new PcscMifareException($"Reading block {block} failed (SW {sw:X4}, {data.Length} bytes)");

        return data;
    }

    private void LoadKey(byte[] key)
    {
        var sw = 0;

        for (var i = 0; i < KeyStructures.Length; i++)
        {
            var index = (keyStructureIndex + i) % KeyStructures.Length;

            (_, sw) = Transmit("Load key", [0xFF, 0x82, KeyStructures[index], 0x00, 0x06, .. key]);

            if (sw != Success) continue;

            keyStructureIndex = index;
            return;
        }

        throw new PcscMifareException($"Reader rejected Load Keys for every key structure (last SW {sw:X4})");
    }

    /// <summary>The reader does not know the instruction or function, as opposed to the card refusing it.</summary>
    private static bool IsUnsupported(int sw) => sw is 0x6D00 or 0x6E00 or 0x6A81;

    private (byte[] Data, int Sw) Transmit(string name, byte[] command)
    {
        var receiveBuffer = new byte[258];

        var received = reader.Transmit(SCardPCI.GetPci(reader.Protocol), command, command.Length, new SCardPCI(), receiveBuffer, receiveBuffer.Length);

        if (received < 2) throw new PcscMifareException($"{name}: reader returned {received} bytes, no status word");

        var data = receiveBuffer[..(received - 2)];
        var sw = receiveBuffer[received - 2] << 8 | receiveBuffer[received - 1];

        log?.Invoke($"{name}: > {Convert.ToHexString(command)} < {sw:X4}{(data.Length > 0 ? " " + Convert.ToHexString(data) : "")}");

        return (data, sw);
    }
}

public class PcscMifareException(string message) : Exception(message);
