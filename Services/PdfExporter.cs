using System.Globalization;
using System.IO;
using System.Text;

namespace NDFMS.Services;

/// <summary>
/// Lightweight, zero-dependency PDF 1.4 generator for NDFMS financial reports and audit exports.
/// </summary>
public static class PdfExporter
{
    public static void ExportTable(
        string filePath,
        string reportTitle,
        string organizationName,
        string subtitle,
        string[] headers,
        double[] colWeights,
        IEnumerable<string[]> rows,
        string? summaryText = null,
        bool landscape = true)
    {
        double pageW = landscape ? 792 : 612;
        double pageH = landscape ? 612 : 792;
        double margin = 36;
        double contentW = pageW - margin * 2;
        double rowH = 20;
        double headerRowH = 24;

        double totalWeight = colWeights.Sum();
        double[] colWidths = colWeights.Select(w => contentW * (w / totalWeight)).ToArray();
        var rowList = rows.ToList();

        // Paginate rows
        var pages = new List<List<string[]>>();
        int firstPageCap = (int)((pageH - margin * 2 - 115 - (summaryText != null ? 28 : 0)) / rowH);
        int nextPageCap = (int)((pageH - margin * 2 - 70) / rowH);
        firstPageCap = Math.Max(5, firstPageCap);
        nextPageCap = Math.Max(8, nextPageCap);

        if (rowList.Count == 0)
        {
            pages.Add([]);
        }
        else
        {
            int idx = 0;
            pages.Add(rowList.Skip(idx).Take(firstPageCap).ToList());
            idx += firstPageCap;
            while (idx < rowList.Count)
            {
                pages.Add(rowList.Skip(idx).Take(nextPageCap).ToList());
                idx += nextPageCap;
            }
        }

        // Build PDF objects
        var objects = new List<string>();
        // 1: Catalog, 2: Pages, 3: Helvetica, 4: Helvetica-Bold
        objects.Add("<< /Type /Catalog /Pages 2 0 R >>");
        objects.Add(""); // placeholder for Pages
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");

        var pageObjIds = new List<int>();
        for (int p = 0; p < pages.Count; p++)
        {
            var sb = new StringBuilder();
            double y = pageH - margin;

            // Top Banner on page 1, compact header on subsequent pages
            if (p == 0)
            {
                // Dark pine header bar (#0B2B26)
                sb.AppendLine($"0.043 0.169 0.149 rg {F(margin)} {F(y - 54)} {F(contentW)} 54 re f");
                sb.AppendLine("1 1 1 rg");
                sb.AppendLine($"BT /F2 15 Tf {F(margin + 14)} {F(y - 24)} Td ({Esc(reportTitle)}) Tj ET");
                sb.AppendLine("0.855 0.945 0.871 rg");
                sb.AppendLine($"BT /F1 9.5 Tf {F(margin + 14)} {F(y - 40)} Td ({Esc(organizationName)}  |  {Esc(subtitle)}) Tj ET");

                string genText = $"Generated: {DateTime.Now:MMM dd, yyyy h:mm tt}";
                sb.AppendLine($"BT /F1 8.5 Tf {F(pageW - margin - 175)} {F(y - 24)} Td ({Esc(genText)}) Tj ET");
                y -= 68;
            }
            else
            {
                sb.AppendLine("0.086 0.220 0.196 rg");
                sb.AppendLine($"BT /F2 11 Tf {F(margin)} {F(y - 14)} Td ({Esc(reportTitle)} (continued)) Tj ET");
                y -= 26;
            }

            // Table Header (#163832)
            sb.AppendLine($"0.086 0.220 0.196 rg {F(margin)} {F(y - headerRowH)} {F(contentW)} {F(headerRowH)} re f");
            sb.AppendLine("1 1 1 rg");
            double cx = margin;
            for (int c = 0; c < headers.Length; c++)
            {
                string hTxt = FitText(headers[c], colWidths[c] - 10, 8.5);
                sb.AppendLine($"BT /F2 8.5 Tf {F(cx + 6)} {F(y - 15.5)} Td ({Esc(hTxt)}) Tj ET");
                cx += colWidths[c];
            }
            y -= headerRowH;

            // Table Rows
            var pageRows = pages[p];
            if (pageRows.Count == 0)
            {
                sb.AppendLine("0.298 0.420 0.384 rg");
                sb.AppendLine($"BT /F1 9 Tf {F(margin + 8)} {F(y - 18)} Td (No records match the selected filters.) Tj ET");
                y -= rowH;
            }
            else
            {
                for (int r = 0; r < pageRows.Count; r++)
                {
                    if (r % 2 == 1)
                    {
                        sb.AppendLine($"0.949 0.973 0.953 rg {F(margin)} {F(y - rowH)} {F(contentW)} {F(rowH)} re f");
                    }
                    // subtle bottom border
                    sb.AppendLine($"0.85 0.91 0.87 RG 0.5 w {F(margin)} {F(y - rowH)} m {F(margin + contentW)} {F(y - rowH)} l S");

                    sb.AppendLine("0.020 0.122 0.125 rg");
                    cx = margin;
                    var vals = pageRows[r];
                    for (int c = 0; c < headers.Length && c < vals.Length; c++)
                    {
                        string cell = FitText(SanitizePdfText(vals[c]), colWidths[c] - 10, 8.2);
                        sb.AppendLine($"BT /F1 8.2 Tf {F(cx + 6)} {F(y - 13.5)} Td ({Esc(cell)}) Tj ET");
                        cx += colWidths[c];
                    }
                    y -= rowH;
                }
            }

            // Summary banner on last page
            if (p == pages.Count - 1 && !string.IsNullOrWhiteSpace(summaryText))
            {
                y -= 10;
                sb.AppendLine($"0.855 0.945 0.871 rg {F(margin)} {F(y - 24)} {F(contentW)} 24 re f");
                sb.AppendLine("0.086 0.220 0.196 rg");
                sb.AppendLine($"BT /F2 9 Tf {F(margin + 10)} {F(y - 15.5)} Td ({Esc(SanitizePdfText(summaryText))}) Tj ET");
            }

            // Footer
            sb.AppendLine("0.298 0.420 0.384 rg");
            sb.AppendLine($"BT /F1 8 Tf {F(margin)} {F(margin - 14)} Td (NDFMS - NGO Donation and Fund Management System) Tj ET");
            sb.AppendLine($"BT /F1 8 Tf {F(pageW - margin - 65)} {F(margin - 14)} Td (Page {p + 1} of {pages.Count}) Tj ET");

            byte[] streamBytes = Encoding.Latin1.GetBytes(sb.ToString());
            int contentId = objects.Count + 1;
            objects.Add($"<< /Length {streamBytes.Length} >>\nstream\n{sb}endstream");

            int pageId = objects.Count + 1;
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {F(pageW)} {F(pageH)}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentId} 0 R >>");
            pageObjIds.Add(pageId);
        }

        WritePdfFile(filePath, objects, pageObjIds);
    }

    public record BoardSection(string Title, string Subtitle, string[] Headers, double[] Weights, List<string[]> Rows, string Summary);

    public static void ExportBoardPack(string filePath, string organizationName, string subtitle, IReadOnlyList<BoardSection> sections)
    {
        double pageW = 792, pageH = 612, margin = 36, contentW = pageW - margin * 2;
        double rowH = 19, headerRowH = 23;
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>"
        };
        var pageObjIds = new List<int>();

        void AddPage(StringBuilder sb)
        {
            byte[] streamBytes = Encoding.Latin1.GetBytes(sb.ToString());
            int contentId = objects.Count + 1;
            objects.Add($"<< /Length {streamBytes.Length} >>\nstream\n{sb}endstream");
            int pageId = objects.Count + 1;
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {F(pageW)} {F(pageH)}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentId} 0 R >>");
            pageObjIds.Add(pageId);
        }

        // Cover & Executive Summary Page
        var cov = new StringBuilder();
        double cy = pageH - margin;
        cov.AppendLine($"0.043 0.169 0.149 rg {F(margin)} {F(cy - 76)} {F(contentW)} 76 re f");
        cov.AppendLine("1 1 1 rg");
        cov.AppendLine($"BT /F2 20 Tf {F(margin + 20)} {F(cy - 34)} Td ({Esc("FINANCIAL BOARD PACK")}) Tj ET");
        cov.AppendLine("0.855 0.945 0.871 rg");
        cov.AppendLine($"BT /F1 11 Tf {F(margin + 20)} {F(cy - 56)} Td ({Esc(organizationName)}  |  {Esc(subtitle)}) Tj ET");
        cy -= 104;

        cov.AppendLine("0.086 0.220 0.196 rg");
        cov.AppendLine($"BT /F2 13 Tf {F(margin)} {F(cy)} Td ({Esc("Executive Summary")}) Tj ET");
        cy -= 22;

        foreach (var sec in sections)
        {
            cov.AppendLine($"0.949 0.973 0.953 rg {F(margin)} {F(cy - 44)} {F(contentW)} 44 re f");
            cov.AppendLine($"0.81 0.89 0.83 RG 0.8 w {F(margin)} {F(cy - 44)} {F(contentW)} 44 re S");
            cov.AppendLine("0.086 0.220 0.196 rg");
            cov.AppendLine($"BT /F2 10.5 Tf {F(margin + 12)} {F(cy - 18)} Td ({Esc(sec.Title)}) Tj ET");
            cov.AppendLine("0.020 0.122 0.125 rg");
            cov.AppendLine($"BT /F1 9.5 Tf {F(margin + 12)} {F(cy - 34)} Td ({Esc(sec.Summary)}) Tj ET");
            cy -= 54;
        }
        cov.AppendLine("0.298 0.420 0.384 rg");
        cov.AppendLine($"BT /F1 8.5 Tf {F(margin)} {F(margin)} Td (NDFMS Board Pack  |  Generated {Esc(DateTime.Now.ToString("MMM dd, yyyy h:mm tt"))}) Tj ET");
        AddPage(cov);

        // Individual Report Pages
        foreach (var sec in sections)
        {
            double totalWeight = sec.Weights.Sum();
            double[] colWidths = sec.Weights.Select(w => contentW * (w / totalWeight)).ToArray();
            int cap = Math.Max(6, (int)((pageH - margin * 2 - 110) / rowH));
            var chunks = sec.Rows.Count == 0 ? [[]] : sec.Rows.Chunk(cap).Select(c => c.ToList()).ToList();

            for (int p = 0; p < chunks.Count; p++)
            {
                var sb = new StringBuilder();
                double y = pageH - margin;
                sb.AppendLine($"0.043 0.169 0.149 rg {F(margin)} {F(y - 44)} {F(contentW)} 44 re f");
                sb.AppendLine("1 1 1 rg");
                sb.AppendLine($"BT /F2 13 Tf {F(margin + 14)} {F(y - 20)} Td ({Esc(sec.Title)}{(p > 0 ? " (cont.)" : "")}) Tj ET");
                sb.AppendLine("0.855 0.945 0.871 rg");
                sb.AppendLine($"BT /F1 8.5 Tf {F(margin + 14)} {F(y - 35)} Td ({Esc(sec.Subtitle)}) Tj ET");
                y -= 56;

                sb.AppendLine($"0.086 0.220 0.196 rg {F(margin)} {F(y - headerRowH)} {F(contentW)} {F(headerRowH)} re f");
                sb.AppendLine("1 1 1 rg");
                double cx = margin;
                for (int c = 0; c < sec.Headers.Length; c++)
                {
                    sb.AppendLine($"BT /F2 8.2 Tf {F(cx + 6)} {F(y - 15)} Td ({Esc(FitText(sec.Headers[c], colWidths[c] - 10, 8.2))}) Tj ET");
                    cx += colWidths[c];
                }
                y -= headerRowH;

                var chunk = chunks[p];
                for (int r = 0; r < chunk.Count; r++)
                {
                    if (r % 2 == 1)
                        sb.AppendLine($"0.949 0.973 0.953 rg {F(margin)} {F(y - rowH)} {F(contentW)} {F(rowH)} re f");
                    sb.AppendLine($"0.85 0.91 0.87 RG 0.5 w {F(margin)} {F(y - rowH)} m {F(margin + contentW)} {F(y - rowH)} l S");
                    sb.AppendLine("0.020 0.122 0.125 rg");
                    cx = margin;
                    for (int c = 0; c < sec.Headers.Length && c < chunk[r].Length; c++)
                    {
                        sb.AppendLine($"BT /F1 8 Tf {F(cx + 6)} {F(y - 13)} Td ({Esc(FitText(SanitizePdfText(chunk[r][c]), colWidths[c] - 10, 8))}) Tj ET");
                        cx += colWidths[c];
                    }
                    y -= rowH;
                }

                if (p == chunks.Count - 1)
                {
                    y -= 8;
                    sb.AppendLine($"0.855 0.945 0.871 rg {F(margin)} {F(y - 22)} {F(contentW)} 22 re f");
                    sb.AppendLine("0.086 0.220 0.196 rg");
                    sb.AppendLine($"BT /F2 8.5 Tf {F(margin + 10)} {F(y - 14.5)} Td ({Esc(SanitizePdfText(sec.Summary))}) Tj ET");
                }
                AddPage(sb);
            }
        }

        WritePdfFile(filePath, objects, pageObjIds);
    }

    public static void ExportDocument(
        string filePath,
        string docTitle,
        string docNo,
        string organizationName,
        IReadOnlyList<(string Label, string Value)> fields,
        string amountLabel,
        string amountValue,
        string sigLeftTitle,
        string sigLeftName,
        string sigRightTitle,
        string sigRightName,
        string? verificationCode = null)
    {
        double pageW = 612, pageH = 792, margin = 44, contentW = pageW - margin * 2;
        var sb = new StringBuilder();
        double y = pageH - margin;

        // Top Pine Header
        sb.AppendLine($"0.043 0.169 0.149 rg {F(margin)} {F(y - 64)} {F(contentW)} 64 re f");
        sb.AppendLine("1 1 1 rg");
        sb.AppendLine($"BT /F2 17 Tf {F(margin + 18)} {F(y - 28)} Td ({Esc(docTitle)}) Tj ET");
        sb.AppendLine("0.855 0.945 0.871 rg");
        sb.AppendLine($"BT /F1 10 Tf {F(margin + 18)} {F(y - 46)} Td ({Esc(organizationName)}) Tj ET");
        sb.AppendLine($"BT /F2 12 Tf {F(pageW - margin - 140)} {F(y - 28)} Td ({Esc(docNo)}) Tj ET");
        sb.AppendLine($"BT /F1 9 Tf {F(pageW - margin - 140)} {F(y - 46)} Td (Issued: {Esc(DateTime.Now.ToString("MMM dd, yyyy"))}) Tj ET");
        y -= 86;

        // Amount Highlight Box
        sb.AppendLine($"0.855 0.945 0.871 rg {F(margin)} {F(y - 48)} {F(contentW)} 48 re f");
        sb.AppendLine($"0.137 0.325 0.278 RG 1 w {F(margin)} {F(y - 48)} {F(contentW)} 48 re S");
        sb.AppendLine("0.086 0.220 0.196 rg");
        sb.AppendLine($"BT /F2 10 Tf {F(margin + 16)} {F(y - 20)} Td ({Esc(amountLabel.ToUpperInvariant())}) Tj ET");
        sb.AppendLine($"BT /F2 18 Tf {F(margin + 16)} {F(y - 39)} Td ({Esc(SanitizePdfText(amountValue))}) Tj ET");
        y -= 70;

        // Details rows
        foreach (var (lbl, val) in fields)
        {
            sb.AppendLine($"0.85 0.91 0.87 RG 0.6 w {F(margin)} {F(y - 22)} m {F(margin + contentW)} {F(y - 22)} l S");
            sb.AppendLine("0.298 0.420 0.384 rg");
            sb.AppendLine($"BT /F2 9.5 Tf {F(margin + 6)} {F(y - 14)} Td ({Esc(lbl)}) Tj ET");
            sb.AppendLine("0.020 0.122 0.125 rg");
            sb.AppendLine($"BT /F1 10 Tf {F(margin + 165)} {F(y - 14)} Td ({Esc(FitText(SanitizePdfText(val), contentW - 175, 10))}) Tj ET");
            y -= 28;
        }

        // Verification Seal Box
        if (!string.IsNullOrWhiteSpace(verificationCode))
        {
            y -= 10;
            sb.AppendLine($"0.949 0.973 0.953 rg {F(margin)} {F(y - 30)} {F(contentW)} 30 re f");
            sb.AppendLine($"0.557 0.714 0.608 RG 0.8 w {F(margin)} {F(y - 30)} {F(contentW)} 30 re S");
            sb.AppendLine("0.086 0.220 0.196 rg");
            sb.AppendLine($"BT /F2 9.5 Tf {F(margin + 12)} {F(y - 19)} Td (Authenticity Seal: {Esc(verificationCode)}   (Verify inside NDFMS Verify Document)) Tj ET");
            y -= 36;
        }

        // Signature Block
        y -= 44;
        double sigW = (contentW - 40) / 2;
        sb.AppendLine($"0.086 0.220 0.196 RG 0.8 w {F(margin)} {F(y)} m {F(margin + sigW)} {F(y)} l S");
        sb.AppendLine($"{F(margin + sigW + 40)} {F(y)} m {F(margin + contentW)} {F(y)} l S");
        sb.AppendLine("0.020 0.122 0.125 rg");
        sb.AppendLine($"BT /F2 9.5 Tf {F(margin)} {F(y - 14)} Td ({Esc(sigLeftName)}) Tj ET");
        sb.AppendLine($"BT /F2 9.5 Tf {F(margin + sigW + 40)} {F(y - 14)} Td ({Esc(sigRightName)}) Tj ET");
        sb.AppendLine("0.298 0.420 0.384 rg");
        sb.AppendLine($"BT /F1 8.5 Tf {F(margin)} {F(y - 27)} Td ({Esc(sigLeftTitle)}) Tj ET");
        sb.AppendLine($"BT /F1 8.5 Tf {F(margin + sigW + 40)} {F(y - 27)} Td ({Esc(sigRightTitle)}) Tj ET");

        // Footer
        sb.AppendLine($"BT /F1 8 Tf {F(margin)} {F(margin)} Td (NDFMS Official Record  |  Generated {Esc(DateTime.Now.ToString("MMM dd, yyyy h:mm tt"))}) Tj ET");

        var contentStr = sb.ToString();
        var contentBytes = Encoding.Latin1.GetBytes(contentStr);
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {F(pageW)} {F(pageH)}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents 6 0 R >>",
            $"<< /Length {contentBytes.Length} >>\nstream\n{contentStr}endstream"
        };
        WritePdfFile(filePath, objects, [5]);
    }

    static void WritePdfFile(string filePath, List<string> objects, List<int> pageObjIds)
    {
        objects[1] = $"<< /Type /Pages /Kids [{string.Join(" ", pageObjIds.Select(id => $"{id} 0 R"))}] /Count {pageObjIds.Count} >>";
        var enc = Encoding.Latin1;
        try
        {
            using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
            using var bw = new BinaryWriter(fs, enc);
            bw.Write(enc.GetBytes("%PDF-1.4\n"));
            var offsets = new List<long>();
            for (int i = 0; i < objects.Count; i++)
            {
                offsets.Add(fs.Position);
                bw.Write(enc.GetBytes($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"));
            }
            long xrefPos = fs.Position;
            bw.Write(enc.GetBytes($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
            foreach (var off in offsets) bw.Write(enc.GetBytes($"{off:0000000000} 00000 n \n"));
            bw.Write(enc.GetBytes($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF"));
        }
        catch (IOException)
        {
            throw new BusinessException("Cannot save the PDF because the destination file is currently open in another program. Close it and try again.");
        }
    }

    static string SanitizePdfText(string? s)
        => (s ?? "").Replace("₱", "PHP ").Replace("•", "-").Replace("—", "-").Replace("–", "-");

    static string FitText(string s, double maxPts, double fontSize)
    {
        double avgCharW = fontSize * 0.52;
        int maxChars = Math.Max(3, (int)(maxPts / avgCharW));
        return s.Length <= maxChars ? s : s[..(maxChars - 3)] + "...";
    }

    static string Esc(string s)
        => SanitizePdfText(s).Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");

    static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
