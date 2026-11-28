Option Explicit

Sub CheckTableCitations()

    Dim doc As Document
    Dim report As Document
    Dim para As Paragraph
    Dim fld As Field

    Dim captions As Object
    Dim captionParagraphs As Object
    Dim referenceCounts As Object

    Dim re As Object
    Dim matches As Object

    Dim key As Variant
    Dim captionText As String
    Dim tableNumber As String
    Dim pattern As String
    Dim isCaption As Boolean

    Dim totalCited As Long
    Dim totalUncited As Long

    Dim tbl As Table
    Dim row As Long

    Set doc = ActiveDocument

    Set captions = CreateObject("Scripting.Dictionary")
    Set captionParagraphs = CreateObject("Scripting.Dictionary")
    Set referenceCounts = CreateObject("Scripting.Dictionary")

    Set re = CreateObject("VBScript.RegExp")

    re.Global = True
    re.IgnoreCase = True

    '---------------------------------------
    ' PASS 1: Find all table captions
    '---------------------------------------

    For Each para In doc.Paragraphs

        isCaption = False

        For Each fld In para.Range.Fields

            If InStr(1, fld.Code.Text, "SEQ Table", vbTextCompare) > 0 Then
                isCaption = True
                Exit For
            End If

        Next fld

        If isCaption Then

            captionParagraphs(CStr(para.Range.Start)) = True

            captionText = Replace(para.Range.Text, Chr(13), "")
            captionText = Replace(captionText, Chr(7), "")
            captionText = Trim(captionText)

            re.Pattern = "\bTable\s*([0-9]+([.-][0-9]+)*)"

            If re.Test(captionText) Then

                Set matches = re.Execute(captionText)

                tableNumber = matches(0).SubMatches(0)

                captions(tableNumber) = captionText
                referenceCounts(tableNumber) = 0

            End If

        End If

    Next para

    '---------------------------------------
    ' PASS 2: Find references
    '---------------------------------------

    For Each para In doc.Paragraphs

        If Not captionParagraphs.Exists(CStr(para.Range.Start)) Then

            If Not IsInsideTOC(para.Range, doc) Then

                For Each key In captions.Keys

                    pattern = "\bTables?\s+" & _
                              Replace(CStr(key), ".", "\.") & _
                              "(?![0-9]|[.-][0-9])"

                    re.Pattern = pattern

                    If re.Test(para.Range.Text) Then

                        Set matches = re.Execute(para.Range.Text)

                        referenceCounts(key) = _
                            referenceCounts(key) + matches.Count

                    End If

                Next key

            End If

        End If

    Next para

    '---------------------------------------
    ' PASS 3: Create report
    '---------------------------------------

    Set report = Documents.Add

    report.Content.Text = _
        "TABLE CITATION REPORT" & vbCrLf & vbCrLf

    report.Paragraphs(1).Range.Font.Bold = True
    report.Paragraphs(1).Range.Font.Size = 16

    report.Content.InsertAfter _
        "Source document: " & doc.Name & vbCrLf & _
        "Total tables: " & captions.Count & vbCrLf & vbCrLf

    Set tbl = report.Tables.Add( _
        Range:=report.Content, _
        NumRows:=captions.Count + 1, _
        NumColumns:=4)

    tbl.Cell(1, 1).Range.Text = "Table"
    tbl.Cell(1, 2).Range.Text = "Caption"
    tbl.Cell(1, 3).Range.Text = "References"
    tbl.Cell(1, 4).Range.Text = "Status"

    tbl.Rows(1).Range.Bold = True

    row = 2

    For Each key In captions.Keys

        tbl.Cell(row, 1).Range.Text = "Table " & key
        tbl.Cell(row, 2).Range.Text = captions(key)
        tbl.Cell(row, 3).Range.Text = CStr(referenceCounts(key))

        If referenceCounts(key) > 0 Then

            tbl.Cell(row, 4).Range.Text = "CITED"
            totalCited = totalCited + 1

        Else

            tbl.Cell(row, 4).Range.Text = "NOT CITED"
            totalUncited = totalUncited + 1

        End If

        row = row + 1

    Next key

    tbl.Borders.Enable = True
    tbl.AutoFitBehavior wdAutoFitContent

    report.Content.InsertAfter vbCrLf & _
        "SUMMARY" & vbCrLf & _
        "Cited: " & totalCited & vbCrLf & _
        "Not cited: " & totalUncited

    MsgBox "Table citation check complete!" & vbCrLf & vbCrLf & _
           "Total tables: " & captions.Count & vbCrLf & _
           "Cited: " & totalCited & vbCrLf & _
           "Not cited: " & totalUncited, _
           vbInformation, "Table Citation Checker"

End Sub
