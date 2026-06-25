using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using RagNet.Abstractions;

namespace RagNet.Parsers.Pdf;

/// <summary>
/// Parser for PDF documents using PdfPig.
/// Reconstructs lines from positioned words and classifies them into headings vs paragraphs
/// using font-size analysis (lines whose font size is noticeably larger than the page median
/// are treated as headings).
/// </summary>
public class PdfDocumentParser : IDocumentParser
{
    // A line is considered a heading when its font size exceeds the page median by this factor.
    private const double HeadingSizeFactor = 1.20;

    // Vertical tolerance (in PDF units) for grouping words into the same line.
    private const double LineTolerance = 3.0;

    /// <summary>
    /// Supported file extensions for this parser.
    /// </summary>
    public IReadOnlySet<string> SupportedExtensions { get; } = new HashSet<string> { ".pdf" };

    /// <summary>
    /// Parses a PDF document from a stream and returns its hierarchical representation.
    /// </summary>
    /// <param name="documentStream">Stream of the source file.</param>
    /// <param name="fileName">Name of the file.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Root node of the document's hierarchical tree.</returns>
    public async Task<DocumentNode> ParseAsync(Stream documentStream, string fileName, CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            var rootNode = new DocumentNode
            {
                NodeType = DocumentNodeType.Document,
                Content = fileName,
                Level = 0,
                Metadata = new Dictionary<string, object> { { "fileName", fileName } },
                Children = new List<DocumentNode>()
            };

            using var pdfDocument = PdfDocument.Open(documentStream);
            var currentSectionStack = new Stack<DocumentNode>();
            currentSectionStack.Push(rootNode);

            foreach (var page in pdfDocument.GetPages())
            {
                ct.ThrowIfCancellationRequested();

                var lines = ReconstructLines(page);
                if (lines.Count == 0) continue;

                double medianSize = Median(lines.Select(l => l.FontSize).Where(s => s > 0).ToList());

                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line.Text)) continue;

                    // Heading heuristic: larger-than-median font size and a reasonably short line.
                    bool isHeading = medianSize > 0
                        && line.FontSize >= medianSize * HeadingSizeFactor
                        && line.Text.Length < 120;

                    if (isHeading)
                    {
                        var sectionNode = new DocumentNode
                        {
                            NodeType = DocumentNodeType.Section,
                            Content = line.Text,
                            Level = 1,
                            Metadata = new Dictionary<string, object>
                            {
                                { "page", page.Number },
                                { "fontSize", Math.Round(line.FontSize, 1) }
                            },
                            Children = new List<DocumentNode>()
                        };

                        ((List<DocumentNode>)rootNode.Children).Add(sectionNode);

                        while (currentSectionStack.Count > 1) currentSectionStack.Pop();
                        currentSectionStack.Push(sectionNode);
                    }
                    else
                    {
                        var pNode = new DocumentNode
                        {
                            NodeType = DocumentNodeType.Paragraph,
                            Content = line.Text,
                            Level = currentSectionStack.Peek().Level + 1,
                            Metadata = new Dictionary<string, object> { { "page", page.Number } },
                            Children = new List<DocumentNode>()
                        };
                        ((List<DocumentNode>)currentSectionStack.Peek().Children).Add(pNode);
                    }
                }
            }

            return rootNode;
        }, ct);
    }

    private static List<(string Text, double FontSize)> ReconstructLines(Page page)
    {
        var words = page.GetWords().ToList();
        if (words.Count == 0)
        {
            return new List<(string, double)>();
        }

        // Project words on X-axis to find if there is a vertical gutter (indicating a 2-column layout)
        double minX = words.Min(w => w.BoundingBox.Left);
        double maxX = words.Max(w => w.BoundingBox.Right);
        double span = maxX - minX;

        // Only check for columns if there are enough words and the span is significant
        if (words.Count > 20 && span > 100)
        {
            // We divide the horizontal span into 100 bins
            const int numBins = 100;
            int[] wordCountsInBin = new int[numBins];
            double binWidth = span / numBins;

            foreach (var word in words)
            {
                int startBin = (int)Math.Floor((word.BoundingBox.Left - minX) / binWidth);
                int endBin = (int)Math.Floor((word.BoundingBox.Right - minX) / binWidth);

                startBin = Math.Clamp(startBin, 0, numBins - 1);
                endBin = Math.Clamp(endBin, 0, numBins - 1);

                for (int b = startBin; b <= endBin; b++)
                {
                    wordCountsInBin[b]++;
                }
            }

            // A gutter is a vertical strip near the middle (35% to 65% of the page width)
            // where there are almost no words (e.g., at most 1 or 2 words crossing, like lines or spans).
            // Let's look for a valley in that range.
            int startCheckBin = (int)(numBins * 0.35);
            int endCheckBin = (int)(numBins * 0.65);

            int bestGutterBin = -1;
            int minBinCount = int.MaxValue;
            int continuousZeroBins = 0;
            int maxContinuousZeroBins = 0;
            int zeroBinStart = -1;
            int bestZeroBinStart = -1;

            for (int b = startCheckBin; b <= endCheckBin; b++)
            {
                if (wordCountsInBin[b] == 0)
                {
                    if (continuousZeroBins == 0)
                    {
                        zeroBinStart = b;
                    }
                    continuousZeroBins++;
                    if (continuousZeroBins > maxContinuousZeroBins)
                    {
                        maxContinuousZeroBins = continuousZeroBins;
                        bestZeroBinStart = zeroBinStart;
                    }
                }
                else
                {
                    continuousZeroBins = 0;
                }

                if (wordCountsInBin[b] < minBinCount)
                {
                    minBinCount = wordCountsInBin[b];
                    bestGutterBin = b;
                }
            }

            // If we found a continuous sequence of zero bins of at least 3% of the page span,
            // or if the minimum count bin in the center has extremely low overlap (e.g., <= 1 word)
            // compared to average text densities, we treat it as a column divider.
            double gutterX = -1;
            if (maxContinuousZeroBins >= 3) // At least 3% of span is completely empty
            {
                int midBin = bestZeroBinStart + (maxContinuousZeroBins / 2);
                gutterX = minX + (midBin * binWidth);
            }
            else if (minBinCount <= 1) // Gutter has at most 1 word overlapping
            {
                gutterX = minX + (bestGutterBin * binWidth);
            }

            if (gutterX > 0)
            {
                // Split words into left and right columns
                var leftColumnWords = words.Where(w => w.BoundingBox.Right <= gutterX).ToList();
                var rightColumnWords = words.Where(w => w.BoundingBox.Left >= gutterX).ToList();
                
                // Words that cross the gutter or are ambiguous are assigned to the column where they have the most overlap
                var crossingWords = words.Where(w => w.BoundingBox.Left < gutterX && w.BoundingBox.Right > gutterX).ToList();
                foreach (var word in crossingWords)
                {
                    double leftOverlap = gutterX - word.BoundingBox.Left;
                    double rightOverlap = word.BoundingBox.Right - gutterX;
                    if (leftOverlap > rightOverlap)
                    {
                        leftColumnWords.Add(word);
                    }
                    else
                    {
                        rightColumnWords.Add(word);
                    }
                }

                // If both columns have significant content, reconstruct them separately and concatenate the lines
                if (leftColumnWords.Count > 5 && rightColumnWords.Count > 5)
                {
                    var leftLines = ReconstructLinesFromWords(leftColumnWords);
                    var rightLines = ReconstructLinesFromWords(rightColumnWords);
                    
                    var combinedLines = new List<(string, double)>();
                    combinedLines.AddRange(leftLines);
                    combinedLines.AddRange(rightLines);
                    return combinedLines;
                }
            }
        }

        // Default: treat as single column
        return ReconstructLinesFromWords(words);
    }

    private static List<(string Text, double FontSize)> ReconstructLinesFromWords(List<Word> words)
    {
        if (words.Count == 0)
        {
            return new List<(string, double)>();
        }

        // Group words into lines by their vertical baseline (top-to-bottom), then order left-to-right.
        var ordered = words
            .OrderByDescending(w => w.BoundingBox.Bottom)
            .ThenBy(w => w.BoundingBox.Left)
            .ToList();

        var lines = new List<(string Text, double FontSize)>();
        var currentWords = new List<Word>();
        double currentBaseline = ordered[0].BoundingBox.Bottom;

        foreach (var word in ordered)
        {
            if (Math.Abs(word.BoundingBox.Bottom - currentBaseline) > LineTolerance && currentWords.Count > 0)
            {
                lines.Add(BuildLine(currentWords));
                currentWords.Clear();
            }

            if (currentWords.Count == 0)
            {
                currentBaseline = word.BoundingBox.Bottom;
            }

            currentWords.Add(word);
        }

        if (currentWords.Count > 0)
        {
            lines.Add(BuildLine(currentWords));
        }

        return lines;
    }

    private static (string Text, double FontSize) BuildLine(List<Word> words)
    {
        var ordered = words.OrderBy(w => w.BoundingBox.Left).ToList();
        var text = string.Join(" ", ordered.Select(w => w.Text)).Trim();

        double fontSize = 0;
        foreach (var word in ordered)
        {
            foreach (var letter in word.Letters)
            {
                if (letter.PointSize > fontSize)
                {
                    fontSize = letter.PointSize;
                }
            }
        }

        return (text, fontSize);
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToList();
        int mid = sorted.Count / 2;
        return sorted.Count % 2 == 0
            ? (sorted[mid - 1] + sorted[mid]) / 2.0
            : sorted[mid];
    }
}
