using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace XLedger.Output {
internal static class Document {
    const string S="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    const string R="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    const string P="http://schemas.openxmlformats.org/package/2006/relationships";
    const string T="http://schemas.openxmlformats.org/package/2006/content-types";
    const string C="http://schemas.openxmlformats.org/drawingml/2006/chart";
    const string D="http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
    const string A="http://schemas.openxmlformats.org/drawingml/2006/main";
    const long Exact=999999999999999L;
    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    sealed class Sheet { internal string name; internal string[] head; internal double[] widths; internal IEnumerable<object[]> rows; }
    static object[] Aggregation(Aggregate a,string extra){
        var v=new List<object>{a.source,a.currency};
        if(extra=="date")v.Add(a.date);else if(extra=="category")v.Add(a.category);
        v.AddRange(new object[]{a.count,a.income_minor,a.expense_minor,a.net_minor,a.transfer_minor,a.unknown_minor});return v.ToArray();
    }
    static string[] Headers(string extra){
        var h=new List<string>{"Source","Currency"};
        if(extra=="date")h.Add("Date");else if(extra=="category")h.Add("Category");
        h.AddRange(new[]{"Count","Income minor","Expense minor","Net minor","Transfer minor (signed)","Unknown minor (signed)"});return h.ToArray();
    }
    static IEnumerable<object[]> Coverage(Dataset ds){
        foreach(var s in ds.sources){
            var snap=s.verified_days.Select((d,i)=>new{d,i}).ToDictionary(x=>x.d,x=>s.snapshot_ids[x.i]);
            var partial=new HashSet<string>(s.partial_days);var conflict=new HashSet<string>(s.conflict_days);
            for(var d=OutputData.Day(ds.range.from);d<=OutputData.Day(ds.range.to);d=d.AddDays(1)){
                string day=OutputData.Iso(d),id;bool v=snap.TryGetValue(day,out id);
                yield return new object[]{s.source,s.currency,day,v?"Verified":partial.Contains(day)?"Partial":"Unknown",conflict.Contains(day)?"Yes":"No",s.timezone,s.as_of,id};
            }
        }
    }
    static IEnumerable<object[]> Metadata(Dataset ds){
        yield return new object[]{"Dataset ID",ds.dataset_id};yield return new object[]{"Generated at",ds.generated_at};
        yield return new object[]{"From",ds.range.from};yield return new object[]{"To",ds.range.to};
        yield return new object[]{"Coverage",ds.complete?"Complete":"Partial"};yield return new object[]{"Transaction count",(long)ds.rows.Length};
        yield return new object[]{"Amount unit","Integer minor currency units; source and currency separated; blank totals mean no verified dates."};
        yield return new object[]{"Excel precision","Integers above 15 digits are written as exact text."};
        yield return new object[]{"Daily summary","Only verified days; see Coverage for missing/partial/conflict days."};
        foreach(var w in ds.warnings)yield return new object[]{"Warning",w};
    }
    static Sheet[] Sheets(Dataset ds){
        return new[]{
            new Sheet{name="Summary",head=Headers(""),widths=new[]{30d,13,12,18,18,18,24,24},rows=ds.aggregates.Where(x=>x.dimension=="total").Select(x=>ds.sources.Single(s=>s.source==x.source).verified_days.Length==0?new object[]{x.source,x.currency,0L,null,null,null,null,null}:Aggregation(x,""))},
            new Sheet{name="Transactions",head=new[]{"Source","Date","Time","Category","Merchant","Amount minor","Amount text","Direction","Currency","Transaction ID","Field status"},widths=new[]{30d,14,12,20,36,18,18,14,13,35,48},rows=ds.rows.Select(r=>new object[]{r.source,r.date,r.time,r.category,r.merchant,r.amount_minor,r.amount_text,r.direction,r.currency,r.provider_transaction_id,OutputData.FieldNotes(r)})},
            new Sheet{name="Category Summary",head=Headers("category"),widths=new[]{30d,13,25,12,18,18,18,24,24},rows=ds.aggregates.Where(x=>x.dimension=="category").Select(x=>Aggregation(x,"category"))},
            new Sheet{name="Daily Summary",head=Headers("date"),widths=new[]{30d,13,14,12,18,18,18,24,24},rows=ds.aggregates.Where(x=>x.dimension=="day").Select(x=>Aggregation(x,"date"))},
            new Sheet{name="Coverage",head=new[]{"Source","Currency","Date","Coverage","Conflict","Time zone","As of","Snapshot ID"},widths=new[]{30d,13,14,14,12,22,30,38},rows=Coverage(ds)},
            new Sheet{name="Metadata",head=new[]{"Field","Value"},widths=new[]{24d,90},rows=Metadata(ds)}
        };
    }
    static string MdCell(object x){
        string s=x==null?"":Convert.ToString(x,Inv);
        return s.Replace("&","&amp;").Replace("<","&lt;").Replace(">","&gt;").Replace("|","&#124;").Replace("\\","&#92;").Replace(((char)96).ToString(),"&#96;").Replace("*","&#42;").Replace("_","&#95;").Replace("[","&#91;").Replace("]","&#93;").Replace("\r\n","<br>").Replace("\r","<br>").Replace("\n","<br>");
    }
    static void Md(Stream stream,Dataset ds){
        using(var w=new StreamWriter(stream,OutputData.Utf8,8192,true)){
            w.WriteLine("# Xaya's Ledger\n");w.WriteLine("**Period:** "+ds.range.from+" — "+ds.range.to+"  ");
            w.WriteLine("**Coverage:** "+(ds.complete?"Verified":"Partial / unresolved")+"  ");w.WriteLine("**Dataset ID:** "+MdCell(ds.dataset_id)+"\n");
            w.WriteLine("Amounts are integer minor units, separated by source and currency.\n");
            foreach(var sheet in Sheets(ds)){
                w.WriteLine("## "+sheet.name+"\n");
                w.WriteLine("| "+String.Join(" | ",sheet.head.Select(MdCell))+" |");
                w.WriteLine("| "+String.Join(" | ",sheet.head.Select(x=>"---"))+" |");
                foreach(var row in sheet.rows)w.WriteLine("| "+String.Join(" | ",row.Select(MdCell))+" |");
                w.WriteLine();
            }
        }
    }
    static void Xml(ZipArchive z,string path,Action<XmlWriter> action){
        using(var stream=z.CreateEntry(path,CompressionLevel.Optimal).Open())
        using(var w=XmlWriter.Create(stream,new XmlWriterSettings{Encoding=OutputData.Utf8,CloseOutput=false})){w.WriteStartDocument();action(w);w.WriteEndDocument();}
    }
    static void Start(XmlWriter w,string n,string ns,params string[] attr){w.WriteStartElement(n,ns);for(int i=0;i<attr.Length;i+=2)w.WriteAttributeString(attr[i],attr[i+1]);}
    static void E(XmlWriter w,string n,string ns,params string[] attr){Start(w,n,ns,attr);w.WriteEndElement();}
    static void End(XmlWriter w,int n=1){while(n-->0)w.WriteEndElement();}
    static void V(XmlWriter w,string n,string ns,string v){E(w,n,ns,"val",v);}
    static void X(XmlWriter w,string n,string ns,string v){Start(w,n,ns);w.WriteString(v??"");End(w);}
    static string Col(int i){string r="";for(i++;i>0;i=(i-1)/26)r=(char)('A'+(i-1)%26)+r;return r;}
    static string ExcelText(string raw){
        raw=raw??"";if(raw.Length>32767)throw new InvalidDataException("Excel cell exceeds 32767 characters; use Markdown.");
        raw=Regex.Replace(raw,@"_x[0-9a-fA-F]{4}_",m=>"_x005F_"+m.Value.Substring(1));
        var b=new StringBuilder(raw.Length);
        for(int i=0;i<raw.Length;i++){
            char c=raw[i];if(Char.IsHighSurrogate(c)&&i+1<raw.Length&&Char.IsLowSurrogate(raw[i+1])){b.Append(c);b.Append(raw[++i]);}
            else if(c=='\r'||!XmlConvert.IsXmlChar(c)||Char.IsSurrogate(c))b.Append("_x"+((int)c).ToString("X4",Inv)+"_");else b.Append(c);
        }return b.ToString();
    }
    static void Cell(XmlWriter w,int col,int row,object value,bool header){
        string id=Col(col)+row.ToString(Inv);
        if(value is long&&Math.Abs((decimal)(long)value)<=Exact){
            Start(w,"c",S,"r",id,"s",header?"1":"2","t","n");X(w,"v",S,((long)value).ToString(Inv));End(w);return;
        }
        Start(w,"c",S,"r",id,"s",header?"1":value is long?"3":"0","t","inlineStr");
        Start(w,"is",S);Start(w,"t",S);w.WriteAttributeString("xml","space","http://www.w3.org/XML/1998/namespace","preserve");
        w.WriteString(ExcelText(value==null?"":Convert.ToString(value,Inv)));End(w,3);
    }
    static void Row(XmlWriter w,int r,IEnumerable<object> values,bool header){Start(w,"row",S,"r",r.ToString(Inv));int i=0;foreach(var v in values)Cell(w,i++,r,v,header);End(w);}
    static void Worksheet(ZipArchive z,Sheet sheet,int index,bool chart){
        Xml(z,"xl/worksheets/sheet"+index+".xml",w=>{
            Start(w,"worksheet",S);w.WriteAttributeString("xmlns","r",null,R);
            Start(w,"sheetViews",S);Start(w,"sheetView",S,"workbookViewId","0");E(w,"pane",S,"ySplit","1","topLeftCell","A2","activePane","bottomLeft","state","frozen");E(w,"selection",S,"pane","bottomLeft","activeCell","A2","sqref","A2");End(w,2);
            E(w,"sheetFormatPr",S,"defaultRowHeight","15");Start(w,"cols",S);
            for(int i=0;i<sheet.widths.Length;i++)E(w,"col",S,"min",(i+1).ToString(Inv),"max",(i+1).ToString(Inv),"width",sheet.widths[i].ToString(Inv),"customWidth","1");End(w);
            Start(w,"sheetData",S);Row(w,1,sheet.head,true);int row=1;
            foreach(var values in sheet.rows){if(++row>1048576)throw new InvalidDataException("Excel row limit exceeded; split date range.");Row(w,row,values,false);}End(w);
            E(w,"autoFilter",S,"ref","A1:"+Col(sheet.head.Length-1)+row.ToString(Inv));
            if(chart){Start(w,"drawing",S);w.WriteAttributeString("r","id",R,"rId1");End(w);}End(w);
        });
    }
    static void Relation(XmlWriter w,string id,string suffix,string target){E(w,"Relationship",P,"Id",id,"Type",R+"/"+suffix,"Target",target);}
    static void Types(ZipArchive z,int count,bool chart){
        Xml(z,"[Content_Types].xml",w=>{Start(w,"Types",T);
            E(w,"Default",T,"Extension","rels","ContentType","application/vnd.openxmlformats-package.relationships+xml");
            E(w,"Default",T,"Extension","xml","ContentType","application/xml");
            E(w,"Override",T,"PartName","/xl/workbook.xml","ContentType","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
            E(w,"Override",T,"PartName","/xl/styles.xml","ContentType","application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml");
            for(int i=1;i<=count;i++)E(w,"Override",T,"PartName","/xl/worksheets/sheet"+i+".xml","ContentType","application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
            if(chart){E(w,"Override",T,"PartName","/xl/drawings/drawing1.xml","ContentType","application/vnd.openxmlformats-officedocument.drawing+xml");E(w,"Override",T,"PartName","/xl/charts/chart1.xml","ContentType","application/vnd.openxmlformats-officedocument.drawingml.chart+xml");}End(w);
        });
    }
    static void Styles(ZipArchive z){
        Xml(z,"xl/styles.xml",w=>{Start(w,"styleSheet",S);
            Start(w,"fonts",S,"count","2");Start(w,"font",S);V(w,"sz",S,"11");V(w,"name",S,"Calibri");End(w);Start(w,"font",S);E(w,"b",S);V(w,"sz",S,"11");E(w,"color",S,"rgb","FFFFFFFF");V(w,"name",S,"Calibri");End(w,2);
            Start(w,"fills",S,"count","3");Start(w,"fill",S);E(w,"patternFill",S,"patternType","none");End(w);Start(w,"fill",S);E(w,"patternFill",S,"patternType","gray125");End(w);Start(w,"fill",S);Start(w,"patternFill",S,"patternType","solid");E(w,"fgColor",S,"rgb","FF254764");E(w,"bgColor",S,"indexed","64");End(w,3);
            Start(w,"borders",S,"count","1");Start(w,"border",S);foreach(var side in new[]{"left","right","top","bottom","diagonal"})E(w,side,S);End(w,2);
            Start(w,"cellStyleXfs",S,"count","1");E(w,"xf",S,"numFmtId","0","fontId","0","fillId","0","borderId","0");End(w);
            Start(w,"cellXfs",S,"count","4");E(w,"xf",S,"numFmtId","0","fontId","0","fillId","0","borderId","0","xfId","0");
            E(w,"xf",S,"numFmtId","0","fontId","1","fillId","2","borderId","0","xfId","0","applyFont","1","applyFill","1");
            E(w,"xf",S,"numFmtId","3","fontId","0","fillId","0","borderId","0","xfId","0","applyNumberFormat","1");
            E(w,"xf",S,"numFmtId","49","fontId","0","fillId","0","borderId","0","xfId","0","applyNumberFormat","1");End(w);
            Start(w,"cellStyles",S,"count","1");E(w,"cellStyle",S,"name","Normal","xfId","0","builtinId","0");End(w,2);
        });
    }
    static void Series(XmlWriter w,int index,string label,string column,int first,int last,Aggregate[] days){
        Start(w,"ser",C);V(w,"idx",C,index.ToString(Inv));V(w,"order",C,index.ToString(Inv));Start(w,"tx",C);X(w,"v",C,label);End(w);
        Start(w,"cat",C);Start(w,"strRef",C);X(w,"f",C,"'Daily Summary'!$C$"+first+":$C$"+last);Start(w,"strCache",C);V(w,"ptCount",C,days.Length.ToString(Inv));
        for(int i=0;i<days.Length;i++){Start(w,"pt",C,"idx",i.ToString(Inv));X(w,"v",C,days[i].date);End(w);}End(w,3);
        Start(w,"val",C);Start(w,"numRef",C);X(w,"f",C,"'Daily Summary'!$"+column+"$"+first+":$"+column+"$"+last);Start(w,"numCache",C);X(w,"formatCode",C,"General");V(w,"ptCount",C,days.Length.ToString(Inv));
        for(int i=0;i<days.Length;i++){Start(w,"pt",C,"idx",i.ToString(Inv));X(w,"v",C,(index==0?days[i].income_minor:days[i].expense_minor).ToString(Inv));End(w);}End(w,4);
    }
    static void Chart(ZipArchive z,Aggregate[] days,Aggregate[] all){
        int first=Array.IndexOf(all,days[0])+2,last=first+days.Length-1;
        Xml(z,"xl/worksheets/_rels/sheet1.xml.rels",w=>{Start(w,"Relationships",P);Relation(w,"rId1","drawing","../drawings/drawing1.xml");End(w);});
        Xml(z,"xl/drawings/_rels/drawing1.xml.rels",w=>{Start(w,"Relationships",P);Relation(w,"rId1","chart","../charts/chart1.xml");End(w);});
        Xml(z,"xl/drawings/drawing1.xml",w=>{
            Start(w,"wsDr",D);Start(w,"twoCellAnchor",D);
            Start(w,"from",D);X(w,"col",D,"9");X(w,"colOff",D,"0");X(w,"row",D,"1");X(w,"rowOff",D,"0");End(w);
            Start(w,"to",D);X(w,"col",D,"18");X(w,"colOff",D,"0");X(w,"row",D,"19");X(w,"rowOff",D,"0");End(w);
            Start(w,"graphicFrame",D,"macro","");Start(w,"nvGraphicFramePr",D);E(w,"cNvPr",D,"id","1","name","Daily cash flow");E(w,"cNvGraphicFramePr",D);End(w);Start(w,"xfrm",D);E(w,"off",A,"x","0","y","0");E(w,"ext",A,"cx","0","cy","0");End(w);
            Start(w,"graphic",A);Start(w,"graphicData",A,"uri",C);Start(w,"chart",C);w.WriteAttributeString("r","id",R,"rId1");End(w,4);
            E(w,"clientData",D);End(w,2);
        });
        Xml(z,"xl/charts/chart1.xml",w=>{
            Start(w,"chartSpace",C);Start(w,"chart",C);Start(w,"title",C);Start(w,"tx",C);Start(w,"rich",C);E(w,"bodyPr",A);E(w,"lstStyle",A);Start(w,"p",A);Start(w,"r",A);
            // Title may contain arbitrary input, unlike cells: replace invalid XML characters explicitly.
            string title=days[0].source+" — "+OutputData.Unit(days[0].currency)+" minor units (first "+days.Length+" verified days)";
            X(w,"t",A,new string(title.Select(ch=>XmlConvert.IsXmlChar(ch)?ch:' ').ToArray()));End(w,4);E(w,"layout",C);V(w,"overlay",C,"0");End(w);
            V(w,"autoTitleDeleted",C,"0");Start(w,"plotArea",C);E(w,"layout",C);Start(w,"barChart",C);
            V(w,"barDir",C,"col");V(w,"grouping",C,"clustered");V(w,"varyColors",C,"0");Series(w,0,"Income","E",first,last,days);Series(w,1,"Expense","F",first,last,days);
            V(w,"gapWidth",C,"100");V(w,"overlap",C,"0");V(w,"axId",C,"12345");V(w,"axId",C,"12346");End(w);
            Start(w,"catAx",C);V(w,"axId",C,"12345");Start(w,"scaling",C);V(w,"orientation",C,"minMax");End(w);V(w,"delete",C,"0");V(w,"axPos",C,"b");V(w,"majorTickMark",C,"none");V(w,"minorTickMark",C,"none");V(w,"tickLblPos",C,"nextTo");V(w,"crossAx",C,"12346");V(w,"crosses",C,"autoZero");V(w,"auto",C,"1");V(w,"lblAlgn",C,"ctr");V(w,"lblOffset",C,"100");End(w);
            Start(w,"valAx",C);V(w,"axId",C,"12346");Start(w,"scaling",C);V(w,"orientation",C,"minMax");End(w);V(w,"delete",C,"0");V(w,"axPos",C,"l");E(w,"majorGridlines",C);E(w,"numFmt",C,"formatCode","#,##0","sourceLinked","0");V(w,"majorTickMark",C,"none");V(w,"minorTickMark",C,"none");V(w,"tickLblPos",C,"nextTo");V(w,"crossAx",C,"12345");V(w,"crosses",C,"autoZero");V(w,"crossBetween",C,"between");End(w,2);
            Start(w,"legend",C);V(w,"legendPos",C,"b");E(w,"layout",C);V(w,"overlay",C,"0");End(w);V(w,"plotVisOnly",C,"1");V(w,"dispBlanksAs",C,"gap");End(w,2);
        });
    }
    static void Xlsx(Stream stream,Dataset ds){
        Aggregate[] all=ds.aggregates.Where(x=>x.dimension=="day").ToArray();
        // One source's verified daily amounts only; avoid misleading currency comparisons and precision loss.
        Aggregate[] days=all.GroupBy(x=>x.source).Select(g=>g.Take(31).ToArray()).FirstOrDefault(g=>g.Length>0&&g.All(a=>a.income_minor<=Exact&&a.expense_minor<=Exact));
        bool chart=days!=null;Sheet[] sheets=Sheets(ds);
        using(var z=new ZipArchive(stream,ZipArchiveMode.Create,true)){
            Types(z,sheets.Length,chart);
            Xml(z,"_rels/.rels",w=>{Start(w,"Relationships",P);Relation(w,"rId1","officeDocument","xl/workbook.xml");End(w);});
            Xml(z,"xl/workbook.xml",w=>{Start(w,"workbook",S);w.WriteAttributeString("xmlns","r",null,R);Start(w,"bookViews",S);E(w,"workbookView",S,"activeTab","0");End(w);Start(w,"sheets",S);
                for(int i=0;i<sheets.Length;i++){Start(w,"sheet",S,"name",sheets[i].name,"sheetId",(i+1).ToString(Inv));w.WriteAttributeString("r","id",R,"rId"+(i+1).ToString(Inv));End(w);}End(w,2);});
            Xml(z,"xl/_rels/workbook.xml.rels",w=>{Start(w,"Relationships",P);for(int i=1;i<=sheets.Length;i++)Relation(w,"rId"+i,"worksheet","worksheets/sheet"+i+".xml");Relation(w,"rId"+(sheets.Length+1),"styles","styles.xml");End(w);});
            Styles(z);for(int i=0;i<sheets.Length;i++)Worksheet(z,sheets[i],i+1,i==0&&chart);
            if(chart)Chart(z,days,all);
        }
    }
    static int Main(string[] args){
        Console.OutputEncoding=OutputData.Utf8;
        try{
            if(args.Length==0||args[0]=="help"||args[0]=="--help"){Console.WriteLine("xledger-gen-document --input dataset.json --format xlsx|md --out FILE");return 0;}
            string input=null,format=null,path=null;
            for(int i=0;i<args.Length;i++){string k=args[i];if(i+1>=args.Length)throw new ArgumentException("Missing option value");string v=args[++i];
                if(k=="--input"&&input==null)input=v;else if(k=="--format"&&format==null)format=v;else if(k=="--out"&&path==null)path=v;else throw new ArgumentException("Invalid or duplicate option");}
            if(input==null||path==null||!(format=="xlsx"||format=="md"))throw new ArgumentException("Input, output and format xlsx|md required");
            Dataset ds=OutputData.Load(input);OutputData.WriteAtomic(path,s=>{if(format=="xlsx")Xlsx(s,ds);else Md(s,ds);});return OutputData.Manifest(ds,"document",path);
        }catch(Exception ex){Console.Error.WriteLine(OutputData.Json(new{status="failed",error=ex is ArgumentException||ex is InvalidDataException||ex is IOException?ex.Message:ex.GetType().Name}));return 2;}
    }
}
}
