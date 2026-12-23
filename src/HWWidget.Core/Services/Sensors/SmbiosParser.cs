using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace HWWidgetNext.Services.Sensors;

/// <summary>
/// Parser SMBIOS minimale per la velocità configurata della RAM (tipo 17, Memory Device).
/// La tabella raw si legge con <c>GetSystemFirmwareTable('RSMB', 0)</c>: nessun WMI.
/// Formato RawSMBIOSData: 4 byte (metodo/versione) + uint32 Length + strutture SMBIOS.
/// </summary>
public static class SmbiosParser
{
    private const uint RawSmbiosSignature = 0x52534D42; // 'RSMB' little-endian
    private const int HeaderSize = 8;
    private const int MaxTableBytes = 16 * 1024 * 1024;

    private const byte MemoryDeviceType = 17;
    private const int FormattedHeaderSize = 4;
    private const int SpeedOffset = 0x15;
    private const int ConfiguredClockOffset = 0x20;
    private const int MinLengthForSpeed = 0x17;       // Speed (WORD a 0x15) incluso
    private const int MinLengthForConfigured = 0x22;  // ConfiguredMemoryClockSpeed (WORD a 0x20) incluso
    private const int UnknownSpeed = 0xFFFF;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint firmwareTableProviderSignature, uint firmwareTableId,
        IntPtr buffer, uint bufferSize);

    /// <summary>
    /// Legge la tabella RSMB dal firmware e restituisce "6000 MT/s" (o "4800–6000 MT/s"
    /// se i moduli differiscono); stringa vuota se la tabella non è disponibile o non
    /// contiene moduli con una velocità nota.
    /// </summary>
    public static string ReadMemorySpeedText()
    {
        byte[]? raw = ReadRawTable();
        return raw == null ? "" : MemorySpeedText(raw);
    }

    /// <summary>Parser del blocco completo RawSMBIOSData (header 8 byte + strutture).</summary>
    public static string MemorySpeedText(ReadOnlySpan<byte> rawSystemFirmwareTable)
    {
        if (rawSystemFirmwareTable.Length < HeaderSize) return "";
        int length = BinaryPrimitives.ReadInt32LittleEndian(rawSystemFirmwareTable.Slice(4, 4));
        if (length <= 0) return "";
        int available = Math.Min(rawSystemFirmwareTable.Length - HeaderSize, length);
        if (available <= 0) return "";
        return MemorySpeedTextFromTable(rawSystemFirmwareTable.Slice(HeaderSize, available));
    }

    /// <summary>Parser delle sole strutture SMBIOS (senza header RawSMBIOSData), testabile offline.</summary>
    public static string MemorySpeedTextFromTable(ReadOnlySpan<byte> table)
    {
        int min = int.MaxValue;
        int max = 0;
        int found = 0;
        int position = 0;

        while (position + FormattedHeaderSize <= table.Length)
        {
            byte type = table[position];
            int formattedLength = table[position + 1];
            if (formattedLength < FormattedHeaderSize) break;
            int formattedEnd = position + formattedLength;
            if (formattedEnd > table.Length) break;

            if (type == MemoryDeviceType)
            {
                int speed = ReadConfiguredOrRatedSpeed(table, position, formattedLength);
                if (speed > 0 && speed != UnknownSpeed)
                {
                    if (speed < min) min = speed;
                    if (speed > max) max = speed;
                    found++;
                }
            }

            int next = SkipStringSet(table, formattedEnd);
            if (next <= position) break;
            position = next;
        }

        if (found == 0) return "";
        return min == max ? $"{max} MT/s" : $"{min}–{max} MT/s";
    }

    private static int ReadConfiguredOrRatedSpeed(ReadOnlySpan<byte> table, int position, int formattedLength)
    {
        if (formattedLength >= MinLengthForConfigured)
        {
            int configured = ReadU16(table, position + ConfiguredClockOffset);
            if (configured > 0 && configured != UnknownSpeed) return configured;
        }

        if (formattedLength >= MinLengthForSpeed)
        {
            int speed = ReadU16(table, position + SpeedOffset);
            if (speed > 0 && speed != UnknownSpeed) return speed;
        }

        return 0;
    }

    private static int ReadU16(ReadOnlySpan<byte> table, int offset)
    {
        if (offset < 0 || offset + 2 > table.Length) return 0;
        return BinaryPrimitives.ReadUInt16LittleEndian(table.Slice(offset, 2));
    }

    /// <summary>Salta la string-set (stringhe NUL-terminate + NUL finale) e torna alla struttura successiva.</summary>
    private static int SkipStringSet(ReadOnlySpan<byte> table, int start)
    {
        if (start >= table.Length) return table.Length;
        int i = start;
        while (i + 1 < table.Length)
        {
            if (table[i] == 0 && table[i + 1] == 0) return i + 2;
            i++;
        }

        return table.Length;
    }

    private static byte[]? ReadRawTable()
    {
        try
        {
            uint required = GetSystemFirmwareTable(RawSmbiosSignature, 0, IntPtr.Zero, 0);
            if (required < HeaderSize || required > MaxTableBytes) return null;

            IntPtr buffer = Marshal.AllocHGlobal((int)required);
            try
            {
                uint written = GetSystemFirmwareTable(RawSmbiosSignature, 0, buffer, required);
                if (written < HeaderSize || written > required) return null;
                var raw = new byte[written];
                Marshal.Copy(buffer, raw, 0, (int)written);
                return raw;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            return null;
        }
    }
}
