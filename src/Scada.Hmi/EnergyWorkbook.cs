using System.IO.Compression;
using System.Xml.Linq;
using Shared;

namespace Scada.Hmi;

// Excel Open XML 的最小活頁簿。文字用 inlineStr，電量保留可計算的數值。
internal static class EnergyWorkbook
{
    public static void Write(string path, string summary, EnergyPeriod[] rows)
    {
        using var file = System.IO.File.Create(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        void Add(string name, XElement xml)
        {
            using var stream = zip.CreateEntry(name).Open();
            xml.Save(stream);
        }
        XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";
        XNamespace rels = "http://schemas.openxmlformats.org/package/2006/relationships";
        XNamespace office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XElement Relationship(string type, string target) => new(rels + "Relationships",
            new XElement(rels + "Relationship", new XAttribute("Id","rId1"),
                new XAttribute("Type", office.NamespaceName + "/" + type), new XAttribute("Target", target)));
        Add("[Content_Types].xml", new XElement(types + "Types",
            new XElement(types + "Default", new XAttribute("Extension","rels"),
                new XAttribute("ContentType","application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(types + "Override", new XAttribute("PartName","/xl/workbook.xml"),
                new XAttribute("ContentType","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
            new XElement(types + "Override", new XAttribute("PartName","/xl/worksheets/sheet1.xml"),
                new XAttribute("ContentType","application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))));
        Add("_rels/.rels", Relationship("officeDocument","xl/workbook.xml"));
        Add("xl/_rels/workbook.xml.rels", Relationship("worksheet","worksheets/sheet1.xml"));
        Add("xl/workbook.xml", new XElement(sheet + "workbook",
            new XAttribute(XNamespace.Xmlns + "r", office.NamespaceName),
            new XElement(sheet + "sheets", new XElement(sheet + "sheet",
                new XAttribute("name","電力報表"),new XAttribute("sheetId",1),new XAttribute(office+"id","rId1")))));
        XElement Text(string value) => new(sheet+"c",new XAttribute("t","inlineStr"),
            new XElement(sheet+"is",new XElement(sheet+"t", value)));
        XElement Number(double? value) => value.HasValue
            ? new XElement(sheet+"c", new XElement(sheet+"v",value.Value)) : new XElement(sheet+"c");
        var data = new XElement(sheet+"sheetData",
            new XElement(sheet+"row", Text(summary)),
            new XElement(sheet+"row", Text(ReportsWindow.Note)),
            new XElement(sheet+"row", ReportsWindow.Headers.Take(4).Append("全期涵蓋率 (%)").Select(Text)));
        foreach (var row in rows)
            data.Add(new XElement(sheet+"row", Text(row.Period), Number(row.KWh), Number(row.CumulativeKWh),
                Number(row.CoveredSeconds), Number(row.CoveredSeconds * 100 / row.PeriodSeconds)));
        Add("xl/worksheets/sheet1.xml", new XElement(sheet+"worksheet",
            new XElement(sheet+"cols", new XElement(sheet+"col", new XAttribute("min",1), new XAttribute("max",5),
                new XAttribute("width",24), new XAttribute("customWidth",1))), data));
    }
}
