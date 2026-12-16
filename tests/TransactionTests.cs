using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Reflection;
namespace QingJian
{
    // Every test is isolated in a new transaction which is always rolled back.
    static class TransactionTests
    {
        [DllImport("KtmW32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        static extern SafeFileHandle CreateTransaction(IntPtr a,IntPtr b,int c,int d,int e,int f,string g);
        [DllImport("KtmW32.dll", SetLastError=true)]
        static extern bool RollbackTransaction(SafeFileHandle tx);
        [DllImport("advapi32.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
        static extern int RegCreateKeyTransactedW(SafeRegistryHandle root, string sub, int reserved, string cls,
           int options, int rights, IntPtr security, out SafeRegistryHandle key, out int disposition, SafeFileHandle tx, IntPtr ext);
        [DllImport("advapi32.dll", ExactSpelling=true)]
        static extern int RegQueryInfoKeyW(SafeRegistryHandle key, IntPtr p1, IntPtr p2, IntPtr p3, IntPtr p4,
            IntPtr p5, IntPtr p6, IntPtr p7, IntPtr p8, IntPtr p9, IntPtr p10, out long time);
        static void Test(bool empty, bool stale, bool fail)
        {
            IntPtr z=IntPtr.Zero;
            RegistryGuard.Undo undo=null;
            string leaf="QingJianSynthetic_"+Guid.NewGuid().ToString("N");
            using (var user=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,Environment.Is64BitOperatingSystem? RegistryView.Registry64:RegistryView.Registry32))
            using (var parent=user.OpenSubKey("SOFTWARE",false))
            using (var tx=CreateTransaction(z,z,0,0,0,0,null))
            {
                if(tx.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                try
                {
                    int created; SafeRegistryHandle handle; long stamp;
                    int err=RegCreateKeyTransactedW(parent.Handle,leaf,0,null,0,0xF003F,z,out handle,out created,tx,z);
                    if(err!=0)throw new Win32Exception(err);
                    using(handle)
                    using(var test=RegistryKey.FromHandle(handle))
                    {
                        if(created!=1)throw new Exception("test key was not brand new");
                        if(!empty){test.SetValue("模拟名称","示例软件");test.SetValue("TestNumber",3);}
                        if(RegQueryInfoKeyW(handle,z,z,z,z,z,z,z,z,z,z,out stamp)!=0)throw new Exception("timestamp");
                    }
                    var finding=new Finding(empty?Category.EmptyKey:Category.Leftover,"Demo",@"HKCU\SOFTWARE\"+leaf,"",
                        null,DateTime.FromFileTime(stamp+(stale?-1:0))){Selected=true};
                    var t=typeof(RegistryGuard);var guard=new RegistryGuard();
                    var flags=BindingFlags.Instance|BindingFlags.NonPublic;
                    string backups=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,leaf);
                    if(!fail) Directory.CreateDirectory(backups);
                    t.GetField("batch",flags).SetValue(guard,backups);
                    bool reached=false;
                    try
                    {
                        t.GetMethod("StageLeaf",flags).Invoke(guard,new object[]{parent.Handle,leaf,
                            RegistryGuard.FullName(finding.Path),finding,tx,new Action(delegate{reached=true;})});
                    }catch(TargetInvocationException e)
                    {
                        if(!(stale||fail) || !(e.InnerException is IOException))throw e.InnerException;
                    }
                    if(reached==(stale||fail)) throw new Exception("unexpected result");
                    if(reached)
                    {
                        undo=guard.LastUndo;
                        if(undo==null || undo.Original!=finding.Path || undo.Values.Count!=(empty?0:2))throw new Exception("undo state");
                        string data=File.ReadAllText(Directory.GetFiles(backups,"*.reg")[0]);
                        if(!data.Contains(leaf)||(!empty&&!data.Contains("模拟名称")))throw new Exception("backup mismatch");
                    }
                }
                finally { if(!RollbackTransaction(tx)) throw new Win32Exception(Marshal.GetLastWin32Error()); }
                if(parent.OpenSubKey(leaf)!=null) throw new Exception("rollback failure");
                if(undo!=null)
                {
                    using(var second=CreateTransaction(z,z,0,0,0,0,null))
                    {
                        if(second.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
                        try
                        {
                            undo.Stage(second);
                            try{undo.Stage(second);throw new Exception("restore should not overwrite");}catch(IOException){}
                            SafeRegistryHandle verify;int disposition;
                            int rc=RegCreateKeyTransactedW(parent.Handle,leaf,0,null,0,1,z,out verify,out disposition,second,z);
                            if(rc!=0 || disposition!=2)throw new Exception("restored key not present");
                            using(verify)using(var read=RegistryKey.FromHandle(verify))
                            {
                                if(empty?read.ValueCount!=0:((int)read.GetValue("TestNumber")!=3 || (string)read.GetValue("模拟名称")!="示例软件"))
                                    throw new Exception("raw data mismatch");
                            }
                        }
                        finally{if(!RollbackTransaction(second))throw new Win32Exception(Marshal.GetLastWin32Error());}
                    }
                    if(parent.OpenSubKey(leaf)!=null)throw new Exception("undo rollback failure");
                }
            }
        }
        public static int Main()
        {
            try
            {
                Test(true,false,false);Test(false,false,false);Test(false,true,false);Test(true,false,true);
                Console.WriteLine("Transaction tests passed. All synthetic changes rolled back.");
                return 0;
            }
            catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
