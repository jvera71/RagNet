using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using FluentAssertions;
using RagNet.Abstractions;
using RagNet.Parsers.Office;
using Xunit;

namespace RagNet.Parsers.Office.Tests;

public class ExcelDocumentParserTests
{
    [Fact]
    public void SupportedExtensions_ContainsXlsx()
    {
        new ExcelDocumentParser().SupportedExtensions.Should().Contain(".xlsx");
    }

    [Fact]
    public async Task ParseAsync_EmptyStream_Throws()
    {
        var parser = new ExcelDocumentParser();
        using var stream = new MemoryStream(Array.Empty<byte>());
        await Assert.ThrowsAnyAsync<Exception>(async () => await parser.ParseAsync(stream, "data.xlsx"));
    }

    [Fact]
    public async Task ParseAsync_WithOmittedCells_AlignsColumnsCorrectly()
    {
        // Arrange
        var parser = new ExcelDocumentParser();
        // Row 1 has ColA, ColB, ColC
        // Row 2 has ColA, empty, ColC
        var rows = new[]
        {
            new[] { "ColA", "ColB", "ColC" },
            new[] { "ValueA", null, "ValueC" }
        };
        var xlsxBytes = CreateExcelBytes(rows);
        using var stream = new MemoryStream(xlsxBytes);

        // Act
        var result = await parser.ParseAsync(stream, "test.xlsx");

        // Assert
        result.Should().NotBeNull();
        var sheetSection = result.Children.First();
        sheetSection.NodeType.Should().Be(DocumentNodeType.Section);
        sheetSection.Content.Should().Be("Sheet: Sheet 1");

        var tableNode = sheetSection.Children.First(c => c.NodeType == DocumentNodeType.Table);
        tableNode.Content.Replace("\r\n", "\n").Should().Be("ColA | ColB | ColC\nValueA |  | ValueC");
    }

    private static byte[] CreateExcelBytes(string[][] rows)
    {
        using var stream = new MemoryStream();
        using (var spreadsheetDoc = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbookPart = spreadsheetDoc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();

            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(new SheetData());

            var sheets = spreadsheetDoc.WorkbookPart.Workbook.AppendChild(new Sheets());
            var sheet = new Sheet
            {
                Id = spreadsheetDoc.WorkbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = "Sheet 1"
            };
            sheets.Append(sheet);

            var sheetData = worksheetPart.Worksheet.GetFirstChild<SheetData>()!;

            for (int r = 0; r < rows.Length; r++)
            {
                var row = new Row { RowIndex = (uint)(r + 1) };
                sheetData.Append(row);

                for (int c = 0; c < rows[r].Length; c++)
                {
                    var val = rows[r][c];
                    if (val == null) continue; // Skip cell completely to simulate omitted cells

                    var cellRef = GetCellReference(c, r + 1);
                    var cell = new Cell
                    {
                        CellReference = cellRef,
                        DataType = CellValues.String,
                        CellValue = new CellValue(val)
                    };
                    row.Append(cell);
                }
            }
            workbookPart.Workbook.Save();
        }
        return stream.ToArray();
    }

    private static string GetCellReference(int colIndex, int rowIndex)
    {
        var colLetter = "";
        int temp = colIndex;
        while (temp >= 0)
        {
            colLetter = (char)('A' + (temp % 26)) + colLetter;
            temp = (temp / 26) - 1;
        }
        return $"{colLetter}{rowIndex}";
    }
}
