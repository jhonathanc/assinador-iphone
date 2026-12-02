// SPDX-License-Identifier: AGPL-3.0-only
using iText.IO.Exceptions;
using iText.IO.Source;
using iText.Kernel.Pdf;

namespace Assinador.Core.Pdf;

public sealed class PdfFileReader(string path) : PdfReader(path)
{
    protected override void ReadXref()
    {
        // iText 9.6 searches for startxref using linguistic comparison. Its result
        // can differ from the byte offset under Apple's globalization backend.
        var original = tokens;
        using var tokenizer = new PdfByteTokenizer(original.GetSafeFile());
        tokens = tokenizer;
        try
        {
            base.ReadXref();
        }
        finally
        {
            tokens = original;
            original.Seek(tokenizer.GetPosition());
        }
    }

    private sealed class PdfByteTokenizer : PdfTokenizer
    {
        private readonly RandomAccessFileOrArray source;

        public PdfByteTokenizer(RandomAccessFileOrArray source) : base(source) => this.source = source;

        public override long GetStartxref()
        {
            var marker = "startxref"u8;
            var window = new byte[1024];
            var end = source.Length();
            while (end > 0)
            {
                var count = (int)Math.Min(window.Length, end);
                var start = end - count;
                source.Seek(start);
                source.ReadFully(window, 0, count);
                var index = window.AsSpan(0, count).LastIndexOf(marker);
                if (index >= 0)
                    return start + index;
                if (start == 0)
                    break;
                end = start + marker.Length - 1;
            }
            throw new iText.IO.Exceptions.IOException(IoExceptionMessageConstant.PDF_STARTXREF_NOT_FOUND, this);
        }
    }
}
