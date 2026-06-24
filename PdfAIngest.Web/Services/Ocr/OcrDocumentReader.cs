using Microsoft.Extensions.DataIngestion;

namespace PdfAIngest.Web.Services.Ocr;

/// <summary>
/// The ONE provider-agnostic MEDI reader that composes ANY <see cref="IOcrClient"/>.
///
/// This is the LlamaParse-as-BaseReader shape: a hosted document-AI engine is a *reader*. It depends
/// on the IOcrClient *contract*, so the same reader runs on Foundry Mistral OCR, Mistral-direct, Azure
/// Document Intelligence, or a vision LLM — whatever you inject. There is no per-engine reader and no
/// VisionOnly flag; the engine is a constructor argument.
///
/// It maps the normalized OcrResult -&gt; IngestionDocument, setting element PageNumber + Metadata using
/// the SAME key conventions PdfPigReader established (BoundingBox.*, element_type, ocr_source), so
/// chunks/filters are consistent across readers. Once dotnet/extensions #7516 ships, that element
/// metadata propagates to chunks automatically; until then it lives correctly at the element level.
/// </summary>
public sealed class OcrDocumentReader(IOcrClient ocrClient, OcrOptions? options = null) : IngestionDocumentReader
{
    public override async Task<IngestionDocument> ReadAsync(
        Stream source, string identifier, string mediaType, CancellationToken cancellationToken = default)
    {
        OcrResult result = await ocrClient
            .GetTextAsync(source, mediaType, options, cancellationToken)
            .ConfigureAwait(false);

        var document = new IngestionDocument(identifier);
        string ocrSource = result.OcrSource ?? "ocr";

        foreach (OcrPage page in result.Pages)
        {
            var section = new IngestionDocumentSection();
            section.Metadata["page_number"] = page.Index;
            section.Metadata["ocr_source"] = ocrSource;
            if (page.Confidence is { } pc)
            {
                section.Metadata["confidence"] = pc;
            }

            // The page markdown as a paragraph element carrying page + provenance metadata.
            if (!string.IsNullOrWhiteSpace(page.Markdown))
            {
                var paragraph = new IngestionDocumentParagraph(page.Markdown)
                {
                    Text = page.Markdown,
                    PageNumber = page.Index,
                };
                paragraph.Metadata["ocr_source"] = ocrSource;
                if (page.Confidence is { } c)
                {
                    paragraph.Metadata["confidence"] = c;
                }
                section.Elements.Add(paragraph);
            }

            // Layout blocks with bounding boxes — same key convention as PdfPigReader.
            foreach (OcrBlock block in page.Blocks)
            {
                if (string.IsNullOrWhiteSpace(block.Text))
                {
                    continue;
                }
                var blockPara = new IngestionDocumentParagraph(block.Text)
                {
                    Text = block.Text,
                    PageNumber = page.Index,
                };
                blockPara.Metadata["ocr_source"] = ocrSource;
                if (block.Kind is { } kind)
                {
                    blockPara.Metadata["element_type"] = kind;
                }
                if (block.Confidence is { } bc)
                {
                    blockPara.Metadata["confidence"] = bc;
                }
                AddBBox(blockPara.Metadata, block.BoundingBox);
                section.Elements.Add(blockPara);
            }

            // Tables, already markdown — emitted as table elements so chunkers can keep them whole.
            foreach (OcrTable table in page.Tables)
            {
                var tableEl = new IngestionDocumentParagraph(table.Markdown)
                {
                    Text = table.Markdown,
                    PageNumber = page.Index,
                };
                tableEl.Metadata["ocr_source"] = ocrSource;
                tableEl.Metadata["element_type"] = "table";
                AddBBox(tableEl.Metadata, table.BoundingBox);
                section.Elements.Add(tableEl);
            }

            if (section.Elements.Count > 0)
            {
                document.Sections.Add(section);
            }
        }

        return document;
    }

    private static void AddBBox(IDictionary<string, object?> metadata, OcrBoundingBox? bbox)
    {
        if (bbox is not { } b)
        {
            return;
        }
        metadata["BoundingBox.Left"] = b.Left;
        metadata["BoundingBox.Top"] = b.Top;
        metadata["BoundingBox.Right"] = b.Right;
        metadata["BoundingBox.Bottom"] = b.Bottom;
    }
}
