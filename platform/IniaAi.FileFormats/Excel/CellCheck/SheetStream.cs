using System.Xml;
using System.Xml.Linq;

namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>A worksheet part that is not well-formed XML; <see cref="Original"/> says which workbook holds it.</summary>
internal sealed class SheetUnreadableException(bool original) : Exception
{
    public bool Original { get; } = original;
}

/// <summary>
/// Reads a worksheet part forward, one row at a time, so a sheet of any size costs one row of memory. The children of
/// the root other than <c>sheetData</c> are kept whole: those before the rows once the stream opens, those after once
/// the last row is read.
/// </summary>
internal sealed class SheetStream : IDisposable
{
    private const string SHEET_DATA = "sheetData";
    private const string XMLNS_NAMESPACE = "http://www.w3.org/2000/xmlns/";

    private readonly Stream _content;
    private readonly XmlReader _reader;
    private bool _inRows;

    private SheetStream(Stream content, bool original)
    {
        _content = content;
        _reader = PackageXml.Reader(content);
        Original = original;
        Root = new XElement(CellCheckWorkbook.SpreadsheetMl + SHEET_DATA);
    }

    public bool Original { get; }

    /// <summary>The root element with its attributes and no children.</summary>
    public XElement Root { get; private set; }

    /// <summary>The first <c>sheetData</c> with its attributes and no rows, or null when the sheet has none.</summary>
    public XElement? SheetData { get; private set; }

    public int SheetDataCount { get; private set; }

    /// <summary>Whether <c>sheetData</c> holds text of its own between its rows, which Excel never writes.</summary>
    public bool TextInRows { get; private set; }

    /// <summary>The root's other children in order.</summary>
    public List<XElement> Outside { get; } = [];

    public static SheetStream Open(CellCheckPackage package, string part)
    {
        var sheet = new SheetStream(package.Open(part), package.IsOriginal);
        try
        {
            sheet.Guard(sheet.ReadStart);
            return sheet;
        }
        catch
        {
            sheet.Dispose();
            throw;
        }
    }

    /// <summary>The next child of <c>sheetData</c>, or null after the last, when the rest of the part has been read.</summary>
    public XElement? NextRow()
    {
        XElement? row = null;
        Guard(() => row = ReadRow());
        return row;
    }

    public void Dispose()
    {
        _reader.Dispose();
        _content.Dispose();
    }

    private void ReadStart()
    {
        _ = _reader.MoveToContent();
        if (_reader.NodeType != XmlNodeType.Element)
        {
            throw new SheetUnreadableException(Original);
        }

        Root = Shell(_reader);
        if (_reader.IsEmptyElement)
        {
            _ = _reader.Read();
            return;
        }

        _ = _reader.Read();
        ReadOutside();
    }

    private XElement? ReadRow()
    {
        while (_inRows)
        {
            if (_reader.NodeType == XmlNodeType.Element)
            {
                return (XElement)XNode.ReadFrom(_reader);
            }

            if (_reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
            {
                TextInRows = true;
            }

            if (_reader.NodeType == XmlNodeType.EndElement)
            {
                _ = _reader.Read();
                _inRows = false;
                ReadOutside();
                return null;
            }

            if (!_reader.Read())
            {
                throw new SheetUnreadableException(Original);
            }
        }

        return null;
    }

    /// <summary>Reads the root's children until the first <c>sheetData</c> opens, or to the end of the root.</summary>
    private void ReadOutside()
    {
        while (true)
        {
            if (_reader.NodeType == XmlNodeType.Element)
            {
                if (_reader.LocalName != SHEET_DATA || _reader.NamespaceURI != CellCheckWorkbook.SpreadsheetMl.NamespaceName)
                {
                    Outside.Add((XElement)XNode.ReadFrom(_reader));
                    continue;
                }

                SheetDataCount++;
                if (SheetDataCount > 1)
                {
                    _reader.Skip();
                    continue;
                }

                SheetData = Shell(_reader);
                bool empty = _reader.IsEmptyElement;
                _ = _reader.Read();
                if (!empty)
                {
                    _inRows = true;
                    return;
                }

                continue;
            }

            if (_reader.NodeType == XmlNodeType.EndElement || !_reader.Read())
            {
                return;
            }
        }
    }

    private static XElement Shell(XmlReader reader)
    {
        var element = new XElement(XName.Get(reader.LocalName, reader.NamespaceURI));
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (reader.NamespaceURI != XMLNS_NAMESPACE)
                {
                    element.Add(new XAttribute(XName.Get(reader.LocalName, reader.NamespaceURI), reader.Value));
                }
            }
            while (reader.MoveToNextAttribute());

            _ = reader.MoveToElement();
        }

        return element;
    }

    private void Guard(Action read)
    {
        try
        {
            read();
        }
        catch (XmlException)
        {
            throw new SheetUnreadableException(Original);
        }
        catch (InvalidDataException)
        {
            throw new SheetUnreadableException(Original);
        }
    }
}
