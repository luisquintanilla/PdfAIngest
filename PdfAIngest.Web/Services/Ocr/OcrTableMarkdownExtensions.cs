using System.Text;
using Microsoft.Extensions.AI;

namespace PdfAIngest.Web.Services.Ocr;

/// <summary>
/// App-owned rendering of the package's <see cref="OcrTable"/> to a markdown table: prefer the engine's
/// <see cref="OcrTable.MarkdownRepresentation"/> when present (e.g. Mistral OCR), otherwise build a grid
/// from the structured <see cref="OcrTable.Cells"/> (e.g. Azure Document Intelligence). The abstraction
/// keeps both shapes; turning them into the markdown the ingestion pipeline stores is a consumer concern.
/// </summary>
public static class OcrTableMarkdownExtensions
{
    public static string ToMarkdown(this OcrTable table)
    {
        ArgumentNullException.ThrowIfNull(table);

        if (!string.IsNullOrWhiteSpace(table.MarkdownRepresentation))
        {
            return table.MarkdownRepresentation!;
        }

        if (table.Cells is not { Count: > 0 })
        {
            return string.Empty;
        }

        var grid = new string[table.RowCount, table.ColumnCount];
        foreach (OcrTableCell cell in table.Cells)
        {
            if (cell.RowIndex < table.RowCount && cell.ColumnIndex < table.ColumnCount)
            {
                grid[cell.RowIndex, cell.ColumnIndex] = cell.Content.Replace("|", "\\|").Replace("\n", " ");
            }
        }

        var sb = new StringBuilder();
        for (int r = 0; r < table.RowCount; r++)
        {
            sb.Append("| ");
            for (int c = 0; c < table.ColumnCount; c++)
            {
                sb.Append(grid[r, c] ?? "").Append(" | ");
            }
            sb.AppendLine();
            if (r == 0)
            {
                sb.Append("| ");
                for (int c = 0; c < table.ColumnCount; c++)
                {
                    sb.Append("--- | ");
                }
                sb.AppendLine();
            }
        }
        return sb.ToString().TrimEnd();
    }
}
