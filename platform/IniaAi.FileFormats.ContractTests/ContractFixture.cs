namespace IniaAi.FileFormats.ContractTests;

/// <summary>The committed fixture files, which the build copies next to the test project that runs the contracts.</summary>
public static class ContractFixture
{
    public const string THREE_PAGES_PDF = "Pdf/three-pages.pdf";
    public const string TRUNCATED_PDF = "Pdf/truncated-cross-reference.pdf";
    public const string ROTATED_AND_CROPPED_PDF = "Pdf/rotated-and-cropped.pdf";
    public const string FACING_PAGES_PDF = "Pdf/facing-pages.pdf";
    public const string IMAGE_ONLY_PDF = "Pdf/image-only.pdf";
    public const string PROTECTED_PDF = "Pdf/encrypted.pdf";
    public const string PROTECTED_PDF_AES256 = "Pdf/encrypted-aes256.pdf";
    public const string OWNER_RESTRICTED_PDF = "Pdf/owner-restricted.pdf";
    public const string SIGNED_PDF = "Pdf/signed-encrypted.pdf";
    public const string UNKNOWN_HANDLER_PDF = "Pdf/unknown-security-handler.pdf";
    public const string NAMES_ENCRYPT_PDF = "Pdf/mentions-encrypt.pdf";
    public const string CELL_TEXTS_WORKBOOK = "Excel/cell-texts.xlsx";
    public const string MACRO_WORKBOOK = "Excel/credit-review-template.xlsm";
    public const string EDITABLE_WORKBOOK = "Templates/editable-workbook.xlsx";
    public const string PRINT_SCALED_WORKBOOK = "Excel/print-scaled.xlsx";
    public const string NO_VISIBLE_SHEET_WORKBOOK = "Excel/no-visible-sheet.xlsx";

    /// <summary>
    /// A workbook as an agent leaves it after an edit in the run sandbox. Sheet1 holds the inline text
    /// "Net capital" in A1, 412618 in B1, <c>=B1*2</c> in C1 with its stored result 825236, and
    /// <c>=_xlfn.BITAND(1023,768)</c> in D1 with its stored result 768: LibreOffice calculates BITAND and
    /// ClosedXML does not, so a ClosedXML reader shows 768 only by reading the stored result. A2 keeps the
    /// shared string "Total assets" of the base. ClosedXML 0.105.1 saved the base, with "Total assets" in A2
    /// and 1000 in B2; then, in the agent runtime image v0.4.9,
    /// <c>xlsx-edit in.xlsx edited.xlsx --text "Sheet1!A1" "Net capital" --set "Sheet1!B1" 412618 --set "Sheet1!C1" "=B1*2" --set "Sheet1!D1" "=_xlfn.BITAND(1023,768)"</c>
    /// and <c>xlsx-recalc edited.xlsx --baseline in.xlsx --write-back out.xlsx</c>.
    /// </summary>
    public const string EDITED_IN_PLACE_WORKBOOK = "Excel/edited-in-place.xlsx";
    public const string EDITED_IN_PLACE_TEXT = "Net capital";
    public const string EDITED_IN_PLACE_SHARED_TEXT = "Total assets";
    public const int EDITED_IN_PLACE_NUMBER = 412618;
    public const int EDITED_IN_PLACE_FORMULA_RESULT = 825236;
    public const int EDITED_IN_PLACE_STORED_ONLY_RESULT = 768;
    public const string FILLABLE_WORD_DOCUMENT = "Templates/fillable-document.docx";
    public const string FILLABLE_MACRO_WORD_DOCUMENT = "Templates/fillable-document.docm";
    public const string PROTECTED_WORKBOOK = "Excel/encrypted.xlsx";
    public const string PROTECTED_WORKBOOK_AGILE = "Excel/encrypted-agile.xlsx";
    public const string RIGHTS_MANAGED_PACKAGE = "Excel/rights-managed.xlsx";
    public const string TEN_PAGES_WORD_DOCUMENT = "Word/ten-pages.docx";
    public const string PROTECTED_WORD_DOCUMENT = "Word/encrypted.docx";
    public const string PROTECTED_WORD_DOCUMENT_AGILE = "Word/encrypted-agile.docx";
    public const string PICTURE_WORD_DOCUMENT = "Word/picture-on-first-page.docx";
    public const string LONG_WORD_DOCUMENT = "Word/long-text.docx";
    public const string TEXT_ONLY_EML = "Email/body-text-only-sample.eml";
    public const string SIGNATURE_ONLY_EML = "Email/body-signature-only-sample.eml";
    public const string PASTED_TABLE_EML = "Email/body-pasted-table-sample.eml";
    public const string OUTLOOK_MESSAGE = "Email/monthly-newsletter.msg";

    private const string FOLDER = "ContractFixtures";

    public static byte[] Bytes(string relativePath)
    {
        return File.ReadAllBytes(PathOf(relativePath));
    }

    public static MemoryStream Stream(string relativePath)
    {
        return new MemoryStream(Bytes(relativePath));
    }

    public static string NameOf(string relativePath)
    {
        return Path.GetFileName(relativePath);
    }

    private static string PathOf(string relativePath)
    {
        return Path.Combine(AppContext.BaseDirectory, FOLDER, relativePath);
    }
}
