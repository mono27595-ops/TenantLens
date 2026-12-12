using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using TenantLens.Services;
using Xunit;

namespace TenantLens.Tests;

public sealed class XlsxWriterTests : IDisposable
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private Dictionary<string, XDocument> Write(string sheetName, string[] headers, params string[][] rows)
    {
        var path = _folder.File("export.xlsx");
        XlsxWriter.Write(path, sheetName, headers, rows);

        using var zip = ZipFile.OpenRead(path);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var stream = e.Open();
            return XDocument.Load(stream);
        });
    }

    private static List<List<string>> Cells(XDocument sheet) =>
        sheet.Descendants(Main + "row")
            .Select(r => r.Elements(Main + "c").Select(c => (string)c.Element(Main + "is")!.Element(Main + "t")!).ToList())
            .ToList();

    [Fact]
    public void Writes_a_complete_workbook()
    {
        var parts = Write("Results", new[] { "Name", "Mail" }, new[] { "Jane", "jane@contoso.com" });

        Assert.Equal(
            new[] { "[Content_Types].xml", "_rels/.rels", "xl/_rels/workbook.xml.rels", "xl/styles.xml", "xl/workbook.xml", "xl/worksheets/sheet1.xml" }.Order(),
            parts.Keys.Order());
        Assert.Equal("Results", (string?)parts["xl/workbook.xml"].Descendants(Main + "sheet").Single().Attribute("name"));
    }

    [Fact]
    public void Header_row_is_bold_frozen_and_filtered_and_data_follows()
    {
        var sheet = Write("Results", new[] { "Name", "Mail" }, new[] { "Jane", "jane@contoso.com" }, new[] { "Bob", "bob@contoso.com" })["xl/worksheets/sheet1.xml"];

        Assert.Equal(
            new[] { new[] { "Name", "Mail" }, new[] { "Jane", "jane@contoso.com" }, new[] { "Bob", "bob@contoso.com" } },
            Cells(sheet).Select(r => r.ToArray()));
        var rows = sheet.Descendants(Main + "row").ToList();
        Assert.All(rows[0].Elements(Main + "c"), c => Assert.Equal("1", (string?)c.Attribute("s")));
        Assert.All(rows[1].Elements(Main + "c"), c => Assert.Equal("2", (string?)c.Attribute("s")));
        Assert.Equal("frozen", (string?)sheet.Descendants(Main + "pane").Single().Attribute("state"));
        Assert.Equal("A1:B3", (string?)sheet.Descendants(Main + "autoFilter").Single().Attribute("ref"));
        Assert.Equal(new[] { "A1", "B1", "A2", "B2", "A3", "B3" }, sheet.Descendants(Main + "c").Select(c => (string?)c.Attribute("r")));
    }

    [Fact]
    public void Every_cell_is_text_so_nothing_runs_as_a_formula()
    {
        var sheet = Write("Results", new[] { "Value" }, new[] { "=HYPERLINK(\"https://example.com\",\"click\")" }, new[] { "+1+1" }, new[] { "42" })["xl/worksheets/sheet1.xml"];

        Assert.Empty(sheet.Descendants(Main + "f"));
        Assert.All(sheet.Descendants(Main + "c"), c => Assert.Equal("inlineStr", (string?)c.Attribute("t")));
        Assert.Equal("=HYPERLINK(\"https://example.com\",\"click\")", Cells(sheet)[1][0]);
    }

    [Fact]
    public void Characters_xml_cannot_hold_are_removed_and_long_text_is_cut()
    {
        var sheet = Write("Results", new[] { "Value" }, new[] { "a\u0001b\u0008c\uD800d" }, new[] { "smile \U0001F600" }, new[] { new string('x', 40_000) })["xl/worksheets/sheet1.xml"];
        var cells = Cells(sheet);

        Assert.Equal("abcd", cells[1][0]);
        Assert.Equal("smile \U0001F600", cells[2][0]);
        Assert.Equal(32_767, cells[3][0].Length);
    }

    [Fact]
    public void Columns_after_z_are_named_aa_ab()
    {
        var headers = Enumerable.Range(1, 28).Select(i => "H" + i).ToArray();
        var sheet = Write("Results", headers, headers)["xl/worksheets/sheet1.xml"];

        Assert.Equal("A1:AB2", (string?)sheet.Descendants(Main + "autoFilter").Single().Attribute("ref"));
        Assert.Equal("AB2", (string?)sheet.Descendants(Main + "c").Last().Attribute("r"));
    }

    [Fact]
    public void Column_widths_follow_the_longest_line_within_limits()
    {
        var sheet = Write("Results", new[] { "A", "Multiline", "Long" },
            new[] { "x", "short\r\n" + new string('y', 30), new string('z', 500) })["xl/worksheets/sheet1.xml"];
        var widths = sheet.Descendants(Main + "col").Select(c => (string?)c.Attribute("width")).ToList();

        Assert.Equal(new[] { "8", "32", "80" }, widths);
    }

    [Fact]
    public void Rows_shorter_than_the_header_are_written_as_they_are()
    {
        var sheet = Write("Results", new[] { "Name", "Mail" }, new[] { "Jane" })["xl/worksheets/sheet1.xml"];

        Assert.Equal(new[] { "Jane" }, Cells(sheet)[1]);
    }

    [Theory]
    [InlineData("Results: [a/b]*?", "Results ab")]
    [InlineData("'quoted'", "quoted")]
    [InlineData("[]:*?/\\", "Results")]
    [InlineData("", "Results")]
    [InlineData("SharePoint access of jane.doe@contoso.com", "SharePoint access of jane.doe@c")]
    public void Sheet_names_follow_excel_rules(string requested, string expected)
    {
        var workbook = Write(requested, new[] { "Name" })["xl/workbook.xml"];

        Assert.Equal(expected, (string?)workbook.Descendants(Main + "sheet").Single().Attribute("name"));
    }

    [Fact]
    public void An_apostrophe_in_the_sheet_name_is_escaped_in_the_filter_range()
    {
        var workbook = Write("Jane's results", new[] { "Name", "Mail" }, new[] { "Jane", "jane@contoso.com" })["xl/workbook.xml"];

        Assert.Equal("'Jane''s results'!$A$1:$B$2", workbook.Descendants(Main + "definedName").Single().Value);
    }

    [Fact]
    public void An_empty_result_still_writes_the_header()
    {
        var sheet = Write("Results", new[] { "Name" })["xl/worksheets/sheet1.xml"];

        Assert.Single(Cells(sheet));
        Assert.Equal("A1:A1", (string?)sheet.Descendants(Main + "autoFilter").Single().Attribute("ref"));
    }
}
