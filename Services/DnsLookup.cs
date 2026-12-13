using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace TenantLens.Services;

/// <summary>Looks up public DNS records. The health check uses it for SPF, DMARC and DKIM.</summary>
public interface IDnsLookup
{
    /// <summary>The TXT records of a name, each joined from its strings; empty when there are none.</summary>
    IReadOnlyList<string> Txt(string name);

    /// <summary>The target of a CNAME record, or null when there is none.</summary>
    string? Cname(string name);
}

/// <summary>
/// Asks the PC's own DNS resolver through the Windows DNS API, as any other program on the PC does. Only the tenant's
/// domain names are sent, and those are public.
/// </summary>
public sealed partial class WindowsDnsLookup : IDnsLookup
{
    private const ushort TypeTxt = 16;
    private const ushort TypeCname = 5;
    private const int FreeRecordList = 1;

    // DNS_RECORD on 64-bit Windows: two pointers, then type, data length, flags, TTL and a reserved field: 32 bytes.
    private const int TypeOffset = 16;
    private const int DataOffset = 32;

    public IReadOnlyList<string> Txt(string name)
    {
        var records = new List<string>();
        Query(name, TypeTxt, record =>
        {
            // DNS_TXT_DATAW: a count, then an array of string pointers, aligned to 8 bytes.
            var count = Marshal.ReadInt32(record, DataOffset);
            var text = new StringBuilder();
            for (var i = 0; i < count; i++)
            {
                text.Append(Marshal.PtrToStringUni(Marshal.ReadIntPtr(record, DataOffset + 8 + i * IntPtr.Size)));
            }

            records.Add(text.ToString());
        });
        return records;
    }

    public string? Cname(string name)
    {
        string? target = null;
        Query(name, TypeCname, record => target ??= Marshal.PtrToStringUni(Marshal.ReadIntPtr(record, DataOffset)));
        return target;
    }

    private static void Query(string name, ushort type, Action<IntPtr> read)
    {
        if (DnsQuery(name, type, 0, IntPtr.Zero, out var list, IntPtr.Zero) != 0)
        {
            // No such name, no records of this type, or no answer: all mean "no record" for the health check.
            return;
        }

        try
        {
            for (var record = list; record != IntPtr.Zero; record = Marshal.ReadIntPtr(record))
            {
                // The answer can also hold the CNAME chain that led to the records.
                if ((ushort)Marshal.ReadInt16(record, TypeOffset) == type)
                {
                    read(record);
                }
            }
        }
        finally
        {
            DnsRecordListFree(list, FreeRecordList);
        }
    }

    [LibraryImport("dnsapi.dll", EntryPoint = "DnsQuery_W", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DnsQuery(string name, ushort type, uint options, IntPtr extra, out IntPtr results, IntPtr reserved);

    [LibraryImport("dnsapi.dll")]
    private static partial void DnsRecordListFree(IntPtr list, int freeType);
}
