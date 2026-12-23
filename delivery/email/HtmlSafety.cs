using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace XLedger.Mail {
    internal static partial class Program {
        static string ReadBody(string file){
            if(Path.GetExtension(file).Equals(".xlsx",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Use XLSX as an attachment, not text body.");
            byte[] bytes=BytesSmall(file,MaxBody);
            int offset=bytes.Length>=3&&bytes[0]==0xef&&bytes[1]==0xbb&&bytes[2]==0xbf?3:0;
            string value=Utf8.GetString(bytes,offset,bytes.Length-offset);ValidateText(value);return value;
        }
        static void ValidateText(string value){
            if(value.Any(x=>Char.IsControl(x)&&x!='\t'&&x!='\n'&&x!='\r'))throw new ArgumentException("Body must be UTF-8 text without binary/control characters.");
        }
        static string ContentTypeFor(string name){
            switch(Path.GetExtension(name).ToLowerInvariant()){
                case ".txt":return "text/plain";case ".csv":return "text/csv";case ".json":return "application/json";case ".md":return "text/markdown";case ".html":return "text/html";
                case ".xlsx":return "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";default:return "application/octet-stream";
            }
        }
        static readonly HashSet<string> HtmlTags=new HashSet<string>(("html head body title p div span b strong em i u h1 h2 h3 h4 h5 h6 br hr ul ol li table thead tbody tfoot tr th td caption pre code blockquote small sub sup main header footer section article dl dt dd").Split(' '),StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> CssProperties=new HashSet<string>(("color background-color font-family font-size font-weight font-style line-height text-align text-decoration white-space width max-width min-width height padding padding-top padding-bottom padding-left padding-right margin margin-top margin-bottom margin-left margin-right border border-top border-bottom border-left border-right border-color border-width border-style border-collapse border-spacing vertical-align display").Split(' '),StringComparer.OrdinalIgnoreCase);
        static void ValidateStyle(string css){
            // Strict allow-list of static CSS declarations. No URLs, external resources, escapes, CSS variables, or active elements.
            foreach(string declaration in css.Split(';')){
                string v=declaration.Trim();if(v.Length==0)continue;
                int i=v.IndexOf(':');if(i<=0)throw new ArgumentException("Unsupported inline CSS; attach the HTML instead.");
                string key=v.Substring(0,i).Trim(),value=v.Substring(i+1).Trim();
                if(!CssProperties.Contains(key)||!Regex.IsMatch(value,@"^[A-Za-z0-9#%.,'"" \-+]+$")||Regex.IsMatch(value,"(?i)url|expression|javascript|data:|behavior|binding|import"))throw new ArgumentException("Unsupported inline CSS; attach the HTML instead.");
            }
        }
        static string EscapeHtml(string text){return System.Security.SecurityElement.Escape(text??"")??"";}
        static string DatasetHtml(XLedger.Output.Dataset ds){
            var b=new StringBuilder();
            b.Append("<h1 style=\"color: #183b56\">Xaya's Ledger</h1><p>").Append(EscapeHtml(ds.range.from+" to "+ds.range.to)).Append("</p>");
            b.Append("<pre style=\"white-space: pre-wrap\">").Append(EscapeHtml(XLedger.Output.OutputData.Summary(ds))).Append("</pre>");
            foreach(var source in ds.sources){
                b.Append("<h2>").Append(EscapeHtml(source.source)).Append("</h2>");
                b.Append("<p>Verified dates: ").Append(EscapeHtml(String.Join(", ",source.verified_days))).Append("</p>");
                b.Append("<p>Partial dates: ").Append(EscapeHtml(String.Join(", ",source.partial_days))).Append("</p>");
                b.Append("<p>Unknown dates: ").Append(EscapeHtml(String.Join(", ",source.unknown_days))).Append("</p>");
                b.Append("<p>Conflict dates: ").Append(EscapeHtml(String.Join(", ",source.conflict_days))).Append("</p>");
            }
            b.Append("<h2>Records</h2><table border=\"1\" cellpadding=\"5\" style=\"border-collapse: collapse\"><thead><tr>");
            foreach(string header in new[]{"Source","Date","Time","Category","Merchant","Amount text","Currency","Amount (minor units)","Direction","Transaction ID","Field status"})b.Append("<th style=\"background-color: #e7edf5\">").Append(header).Append("</th>");
            b.Append("</tr></thead><tbody>");
            foreach(var row in ds.rows){
                b.Append("<tr>");
                foreach(string cell in new[]{row.source,row.date,row.time,row.category,row.merchant,row.amount_text,row.currency,row.amount_minor.ToString(System.Globalization.CultureInfo.InvariantCulture),row.direction,row.provider_transaction_id,XLedger.Output.OutputData.FieldNotes(row)})b.Append("<td>").Append(EscapeHtml(cell)).Append("</td>");
                b.Append("</tr>");
                if(b.Length>MaxBody)throw new ArgumentException("Detailed HTML exceeds body limit. Use a smaller Dataset range or attach the file.");
            }
            b.Append("</tbody></table>");
            return b.ToString();
        }

        static string SafeHtml(string raw){
            ValidateText(raw);
            // Accept well-formed HTML fragments and simple documents with quoted attributes.
            // Unsupported active/complex markup is rejected rather than silently stripped.
            string candidate=Regex.Replace(raw,@"(?i)^\s*<!doctype\s+html\s*>","");
            candidate=Regex.Replace(candidate,@"(?i)<(br|hr)\s*>","<$1 />").Replace("&nbsp;","&#160;");
            XDocument doc;
            try{
                var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2*MaxBody};
                using(var r=XmlReader.Create(new StringReader("<xledger-root>"+candidate+"</xledger-root>"),settings))doc=XDocument.Load(r,LoadOptions.PreserveWhitespace);
            }catch(XmlException){throw new ArgumentException("HTML body is not a supported static fragment. Use well-formed inline HTML or attach the report.");}
            foreach(var node in doc.DescendantNodes()){
                if(node is XProcessingInstruction||node is XComment||node is XCData)throw new ArgumentException("Unsupported HTML markup; attach the report instead.");
                var e=node as XElement;if(e==null||e==doc.Root)continue;
                if(e.Name.NamespaceName!=""||!HtmlTags.Contains(e.Name.LocalName))throw new ArgumentException("Unsupported HTML element; attach the report instead.");
                foreach(var a in e.Attributes()){
                    string key=a.Name.LocalName.ToLowerInvariant();
                    if(a.IsNamespaceDeclaration||a.Name.NamespaceName!="")throw new ArgumentException("HTML namespaces are unsupported.");
                    if(key=="style"){ValidateStyle(a.Value);continue;}
                    if(new[]{"class","id","lang","title","aria-label"}.Contains(key)){if(a.Value.Any(Char.IsControl))throw new ArgumentException("Unsupported HTML attribute.");continue;}
                    if(new[]{"colspan","rowspan","width","height","cellpadding","cellspacing","border"}.Contains(key)&&Regex.IsMatch(a.Value,@"^\d{1,5}%?$"))continue;
                    if(new[]{"align","valign"}.Contains(key)&&Regex.IsMatch(a.Value,@"^(left|right|center|justify|top|middle|bottom)$",RegexOptions.IgnoreCase))continue;
                    throw new ArgumentException("Unsupported HTML attribute; attach the report instead.");
                }
            }
            var text=new StringBuilder();
            Action<XElement> visit=null;visit=e=>{
                string key=e.Name.LocalName.ToLowerInvariant();
                if(key=="head")return;
                if(key=="br"||key=="hr"){text.AppendLine();return;}
                bool block=new[]{"p","div","li","tr","h1","h2","h3","h4","header","footer","section","article","dt","dd","blockquote"}.Contains(key);
                foreach(var n in e.Nodes()){var child=n as XElement;if(child!=null)visit(child);else if(n is XText)text.Append(((XText)n).Value);}
                if(key=="td"||key=="th")text.Append('\t'); if(block)text.AppendLine();
            };
            visit(doc.Root);
            return text.ToString();
        }
    }
}
