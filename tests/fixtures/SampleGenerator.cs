using System;
using XLedger.Output;
internal static class SampleGenerator {
    static int Main(string[] argv){
        Console.OutputEncoding=OutputData.Utf8;
        try{
            if(argv.Length!=6||argv[0]!="--input"||argv[2]!="--format"||argv[3]!="sample"||argv[4]!="--out")return 2;
            var dataset=OutputData.Load(argv[1]);
            OutputData.WriteText(argv[5],OutputData.Summary(dataset));
            return OutputData.Manifest(dataset,"sample",argv[5]);
        }catch(Exception){return 2;}
    }
}
