using System;
using System.IO;
using XLedger.Output;
internal static class TamperGenerator {
    static int Main(string[] args){
        string input=args[1],path=args[5];var dataset=OutputData.Load(input);
        OutputData.WriteText(path,"Synthetic fixture output");
        File.AppendAllText(Path.Combine(Path.GetDirectoryName(path),"ledger.csv"),"changed by synthetic adversarial fixture");
        return OutputData.Manifest(dataset,"tamper",path);
    }
}