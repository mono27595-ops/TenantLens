using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;

namespace TenantLens.Services;

/// <summary>
/// Writes one table to a minimal Excel workbook (.xlsx), without an external library.
/// The first row is bold, frozen and has filters. Every cell is stored as text, so nothing is run as a formula.
/// </summary>
public static class XlsxWriter
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static void Write(string path, string sheetName, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows)
    {
        var data = rows.ToList();
        var name = SheetName(sheetName);
        var lastCell = Column(headers.Count - 1) + (data.Count + 1);

        using var file = File.Create(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);

        Add(zip, "[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
            <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
            <Default Extension="xml" ContentType="application/xml"/>
            <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
            <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
            </Types>
            """);
        Add(zip, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
            <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);
        Add(zip, "xl/_rels/workbook.xml.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
            <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
            <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
            </Relationships>
            """);
        // Styles: 0 default, 1 bold header, 2 wrapped text aligned to the top for data.
        Add(zip, "xl/styles.xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
            <fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts>
            <fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>
            <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
            <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
            <cellXfs count="3">
            <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
            <xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/>
            <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="top" wrapText="1"/></xf>
            </cellXfs>
            <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
            </styleSheet>
            """);

        Write(zip, "xl/workbook.xml", w =>
        {
            w.WriteStartElement("workbook", Main);
            w.WriteAttributeString("xmlns", "r", null, Relationships);
            w.WriteStartElement("sheets", Main);
            w.WriteStartElement("sheet", Main);
            w.WriteAttributeString("name", name);
            w.WriteAttributeString("sheetId", "1");
            w.WriteAttributeString("id", Relationships, "rId1");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteStartElement("definedNames", Main);
            w.WriteStartElement("definedName", Main);
            w.WriteAttributeString("name", "_xlnm._FilterDatabase");
            w.WriteAttributeString("localSheetId", "0");
            w.WriteAttributeString("hidden", "1");
            w.WriteString($"'{name.Replace("'", "''")}'!$A$1:${Column(headers.Count - 1)}${data.Count + 1}");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        });

        Write(zip, "xl/worksheets/sheet1.xml", w =>
        {
            w.WriteStartElement("worksheet", Main);

            // Freeze the header row.
            w.WriteStartElement("sheetViews", Main);
            w.WriteStartElement("sheetView", Main);
            w.WriteAttributeString("workbookViewId", "0");
            w.WriteStartElement("pane", Main);
            w.WriteAttributeString("ySplit", "1");
            w.WriteAttributeString("topLeftCell", "A2");
            w.WriteAttributeString("activePane", "bottomLeft");
            w.WriteAttributeString("state", "frozen");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();

            // Column widths from the longest line in each column, within limits.
            w.WriteStartElement("cols", Main);
            for (var c = 0; c < headers.Count; c++)
            {
                var longest = data.Select(r => c < r.Count ? LongestLine(r[c]) : 0).Append(headers[c].Length + 4).Max();
                w.WriteStartElement("col", Main);
                w.WriteAttributeString("min", (c + 1).ToString());
                w.WriteAttributeString("max", (c + 1).ToString());
                w.WriteAttributeString("width", Math.Clamp(longest + 2, 8, 80).ToString());
                w.WriteAttributeString("customWidth", "1");
                w.WriteEndElement();
            }
            w.WriteEndElement();

            w.WriteStartElement("sheetData", Main);
            WriteRow(w, 1, headers, style: 1);
            for (var r = 0; r < data.Count; r++)
            {
                WriteRow(w, r + 2, data[r], style: 2);
            }
            w.WriteEndElement();

            w.WriteStartElement("autoFilter", Main);
            w.WriteAttributeString("ref", "A1:" + lastCell);
            w.WriteEndElement();

            w.WriteEndElement();
        });
    }

    private static void WriteRow(XmlWriter w, int row, IReadOnlyList<string> values, int style)
    {
        w.WriteStartElement("row", Main);
        w.WriteAttributeString("r", row.ToString());
        for (var c = 0; c < values.Count; c++)
        {
            w.WriteStartElement("c", Main);
            w.WriteAttributeString("r", Column(c) + row);
            w.WriteAttributeString("t", "inlineStr");
            w.WriteAttributeString("s", style.ToString());
            w.WriteStartElement("is", Main);
            w.WriteStartElement("t", Main);
            w.WriteAttributeString("xml", "space", null, "preserve");
            w.WriteString(Clean(values[c]));
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        }
        w.WriteEndElement();
    }

    /// <summary>Column letters: 0 is A, 25 is Z, 26 is AA.</summary>
    private static string Column(int index)
    {
        var name = string.Empty;
        for (var i = index + 1; i > 0; i = (i - 1) / 26)
        {
            name = (char)('A' + (i - 1) % 26) + name;
        }

        return name;
    }

    private static int LongestLine(string? value) =>
        string.IsNullOrEmpty(value) ? 0 : value.Split('\n').Max(l => l.TrimEnd('\r').Length);

    /// <summary>Excel cells hold at most 32,767 characters, and XML cannot hold most control characters.</summary>
    private static string Clean(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var text = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (i + 1 < value.Length && XmlConvert.IsXmlSurrogatePair(value[i + 1], value[i]))
            {
                text.Append(value, i++, 2);
            }
            else if (XmlConvert.IsXmlChar(value[i]))
            {
                text.Append(value[i]);
            }
        }

        return text.Length > 32767 ? text.ToString(0, 32767) : text.ToString();
    }

    /// <summary>Sheet names have at most 31 characters and cannot contain some symbols.</summary>
    private static string SheetName(string value)
    {
        var name = new string(value.Where(ch => "[]:*?/\\".IndexOf(ch) < 0).ToArray()).Trim('\'').Trim();
        name = name.Length == 0 ? "Results" : name;
        return name.Length > 31 ? name[..31] : name;
    }

    private static void Add(ZipArchive zip, string path, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(path, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static void Write(ZipArchive zip, string path, Action<XmlWriter> body)
    {
        using var stream = zip.CreateEntry(path, CompressionLevel.Optimal).Open();
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        writer.WriteStartDocument(true);
        body(writer);
        writer.WriteEndDocument();
    }
}
