using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
namespace XLedger {
    // The OS-maintained SQLite library is loaded from System32, never from the working folder.

    internal static class Native {
        const string Dll = "winsqlite3.dll";
        internal const int OK=0, ROW=100, DONE=101, BUSY=5, LOCKED=6;
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_open_v2(byte[] name,out IntPtr db,int flags,IntPtr vfs);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_close_v2(IntPtr db);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern IntPtr sqlite3_libversion();
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_prepare_v2(IntPtr db,byte[] sql,int len,out IntPtr stmt,IntPtr tail);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_bind_parameter_count(IntPtr stmt);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_bind_text(IntPtr stmt,int index,byte[] text,int len,IntPtr destroy);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_bind_int64(IntPtr stmt,int index,long val);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_bind_null(IntPtr stmt,int index);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_column_count(IntPtr stmt);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern IntPtr sqlite3_column_name(IntPtr stmt,int i);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_column_type(IntPtr stmt,int i);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern long sqlite3_column_int64(IntPtr stmt,int i);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern IntPtr sqlite3_column_text(IntPtr stmt,int i);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_column_bytes(IntPtr stmt,int i);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_busy_timeout(IntPtr db,int millis);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern IntPtr sqlite3_backup_init(IntPtr dest,byte[] dn,IntPtr source,byte[] sn);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_backup_step(IntPtr obj,int count);
        [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]internal static extern int sqlite3_backup_finish(IntPtr obj);
        internal static byte[] Z(string s){return Encoding.UTF8.GetBytes(s+"\0");}
        internal static string Decode(IntPtr p,int n=-1){if(p==IntPtr.Zero)return null;if(n<0){n=0;while(Marshal.ReadByte(p,n)!=0)n++;}var b=new byte[n];Marshal.Copy(p,b,0,n);return Encoding.UTF8.GetString(b);}
    }
    internal sealed class Db:IDisposable {
        IntPtr handle;
        public string PathName{get;private set;}
        public Db(string path,bool write) {
            PathName=Path.GetFullPath(path);
            if(!write && !File.Exists(PathName))throw new InvalidOperationException("本地账本尚未初始化。");
            if(write)Directory.CreateDirectory(Path.GetDirectoryName(PathName));
            int flags=write?2|4:1;
            var rc=Native.sqlite3_open_v2(Native.Z(PathName),out handle,flags,IntPtr.Zero);
            if(rc!=Native.OK){Dispose();throw new InvalidOperationException("SQLite 打开失败（"+rc+"）。");}
            try {Check(Native.sqlite3_busy_timeout(handle,5000)); Run("PRAGMA foreign_keys=ON");}
            catch{Dispose();throw;}
        }
        public static string EngineVersion(){return Native.Decode(Native.sqlite3_libversion());}
        static void Check(int rc){if(rc!=Native.OK)throw new InvalidOperationException("SQLite 操作失败，错误码 "+rc+"；未提交的写入会回滚。");}
        public List<Dictionary<string,object>> Run(string sql,params object[] values) {
            IntPtr st=IntPtr.Zero; var result=new List<Dictionary<string,object>>();
            try {
                Check(Native.sqlite3_prepare_v2(handle,Native.Z(sql),-1,out st,IntPtr.Zero));
                if(st==IntPtr.Zero)throw new InvalidOperationException("SQL 语句为空。");
                if(Native.sqlite3_bind_parameter_count(st)!=values.Length)throw new ArgumentException("绑定参数数量不匹配。");
                for(int i=0;i<values.Length;i++){
                    object value=values[i];int rc;
                    if(value==null)rc=Native.sqlite3_bind_null(st,i+1);
                    else if(value is long||value is int||value is bool)rc=Native.sqlite3_bind_int64(st,i+1,Convert.ToInt64(value));
                    else {byte[] bytes=Native.Z(Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture));rc=Native.sqlite3_bind_text(st,i+1,bytes,bytes.Length-1,new IntPtr(-1));}
                    Check(rc);
                }
                for(;;) {
                    int rc=Native.sqlite3_step(st); if(rc==Native.DONE)break; if(rc!=Native.ROW)Check(rc);
                    var row=new Dictionary<string,object>();
                    for(int i=0;i<Native.sqlite3_column_count(st);i++){
                        string col=Native.Decode(Native.sqlite3_column_name(st,i));int type=Native.sqlite3_column_type(st,i);
                        object item=type==5?null:type==1?(object)Native.sqlite3_column_int64(st,i):Native.Decode(Native.sqlite3_column_text(st,i),Native.sqlite3_column_bytes(st,i));
                        row[col]=item;
                    }
                    result.Add(row);
                }
                return result;
            } finally {if(st!=IntPtr.Zero)Native.sqlite3_finalize(st);}
        }
        public long Count(string sql,params object[] args){var r=Run(sql,args);return r.Count==0?0:Convert.ToInt64(r[0]["n"]);}
        public void BackupTo(string dest) {
            dest=Path.GetFullPath(dest);Directory.CreateDirectory(Path.GetDirectoryName(dest));
            if(File.Exists(dest)||Directory.Exists(dest))throw new InvalidOperationException("目标已存在，不覆盖。");
            string temp=Path.Combine(Path.GetDirectoryName(dest),".xledger-backup-"+Guid.NewGuid().ToString("N")+".sqlite");
            try {
                using(var reserved=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
                using(var d=new Db(temp,true)){
                    IntPtr b=Native.sqlite3_backup_init(d.handle,Native.Z("main"),handle,Native.Z("main"));
                    if(b==IntPtr.Zero)throw new InvalidOperationException("备份初始化失败。");
                    int final=0;try {
                        int busy=0;
                        for(;;){int r=Native.sqlite3_backup_step(b,128);if(r==Native.DONE)break;if(r==Native.OK)continue;if((r==Native.BUSY||r==Native.LOCKED)&&busy++<20){Thread.Sleep(100);continue;}Check(r);}
                    }finally{final=Native.sqlite3_backup_finish(b);}
                    Check(final);d.Run("PRAGMA journal_mode=DELETE");
                    var check=d.Run("PRAGMA quick_check");if(check.Count!=1||!Object.Equals(check[0]["quick_check"],"ok"))throw new InvalidOperationException("备份一致性检查失败。");
                }
                using(var verify=new Db(temp,false)){var check=verify.Run("PRAGMA quick_check");if(check.Count!=1||!Object.Equals(check[0]["quick_check"],"ok"))throw new InvalidOperationException("备份重新打开验证失败。");}
                File.Move(temp,dest);
            }finally{foreach(var f in new[]{temp,temp+"-wal",temp+"-shm",temp+"-journal"})if(File.Exists(f))File.Delete(f);}
        }
        public void Dispose(){if(handle!=IntPtr.Zero){Native.sqlite3_close_v2(handle);handle=IntPtr.Zero;}}
    }
}
