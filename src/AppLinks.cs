using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace QingJian
{
    // Cross-references are read-only clues. Do not open link targets, run commands,
    // load task arguments or infer that an application is safe to remove.
    internal sealed class AppLinks
    {
        static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
        static readonly string[][] Known={
            new[]{"Chrome","Google Chrome",@"Google\Chrome"},
            new[]{"Firefox","Mozilla Firefox",@"Mozilla\Firefox"},
            new[]{"微信","WeChat",@"Tencent\WeChat"},
            new[]{"Weixin","微信",@"Tencent\Weixin"},
            new[]{"QQ","腾讯QQ",@"Tencent\QQ"},
            new[]{"Steam","Steam",@"Valve\Steam"}
        };
        internal static IEnumerable<string> Names(DesktopApp app)
        {
            if(!RemnantReport.SearchName(app.Name))yield break;
            yield return app.Name;
            if(RemnantReport.SearchName(app.Publisher) && !Same.Equals(app.Name,app.Publisher))
                yield return Path.Combine(app.Publisher,app.Name);
            foreach(var group in Known)
            {
                if(!Same.Equals(group[0],app.Name) && !Same.Equals(group[1],app.Name))continue;
                yield return group[0];yield return group[1];yield return group[2];
            }
        }
        readonly HashSet<string> entries,labels,folders;
        readonly string[] candidates;
        readonly RemnantReport report;
        readonly CancellationToken token;
        internal AppLinks(DesktopApp app,RemnantReport result,IEnumerable<string> roots,CancellationToken cancel)
        {
            token=cancel;report=result;
            candidates=Names(app).Distinct(Same).ToArray();
            entries=new HashSet<string>(result.Items.Select(v=>v.PathName),Same);
            labels=new HashSet<string>(candidates.Where(v=>!v.Contains("\\")),Same);
            folders=new HashSet<string>(Same);
            var common=roots.Where(UpgradeBackup.LocalSyntax).ToArray();
            foreach(string root in common)
                foreach(string name in candidates)folders.Add(Path.Combine(root,name));
            if(!String.IsNullOrEmpty(app.Key) && UpgradeBackup.LocalSyntax(app.Location) && app.Location.Length>3 &&
                !common.Any(root=>SafeStore.Below(root,app.Location.TrimEnd('\\'))))
                folders.Add(app.Location);
        }
        void Evidence(string match,string path)
        {
            if(entries.Add(path))
                report.Items.Add(new AppRemnant{ReadOnly=true,PathName=path,Match=match});
        }
        internal void Keys(HistoryProbe probe)
        {
            foreach(string name in candidates)
            foreach(bool machine in new[]{false,true})
            foreach(string prefix in Environment.Is64BitOperatingSystem?
                new[]{@"SOFTWARE\",@"SOFTWARE\WOW6432Node\"}:new[]{@"SOFTWARE\"})
            {
                string product=prefix+name;
                foreach(string key in Same.Equals(name,@"Google\Chrome")?
                    new[]{product,product+@"\Extensions"}:new[]{product})
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if(probe.Exists(machine,key))Evidence("注册表    ·    产品路径匹配",(machine?"HKLM\\":"HKCU\\")+key);
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception){report.Skipped++;}
                }
            }
        }
        static string Executable(string command)
        {
            string raw=AppSnapshot.Clean(command,4096);
            if(raw.Length==0)return "";
            if(raw[0]=='"')
            {
                int end=raw.IndexOf('"',1);
                if(end<=1)return "";
                raw=raw.Substring(1,end-1);
            }
            else
            {
                int end=raw.IndexOf(".exe ",StringComparison.OrdinalIgnoreCase);
                if(end>0)raw=raw.Substring(0,end+4);
            }
            if(!raw.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return "";
            return UpgradeBackup.LocalSyntax(raw)?raw:"";
        }
        internal void Start(string kind,string name,string path)
        {
            token.ThrowIfCancellationRequested();
            string id=AppSnapshot.Clean(name,480);
            if(id.Length==0)return;
            string target=Executable(path);
            if(target.Length!=0 && folders.Any(f=>SafeStore.Below(target,f)))
                Evidence(kind+"    ·    程序目录匹配",kind+"    "+id+"    →    "+target);
            else if(labels.Contains(Path.GetFileName(id)))
                Evidence(kind+"    ·    仅名称相同",kind+"    "+id);
        }
        void Services()
        {
            using(var root=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services",false))
            {
                if(root==null){report.Skipped++;return;}
                int n=0;
                foreach(string name in root.GetSubKeyNames())
                {
                    token.ThrowIfCancellationRequested();
                    if(++n>4096){report.Skipped++;break;}
                    try
                    {
                        using(var key=KeyUsageInventory.OpenChild(root,name))
                        {
                            if(key==null)continue;
                            var type=key.GetValue("Type");
                            if(!(type is int) || ((int)type&0x30)==0)continue;
                            var image=key.GetValue("ImagePath",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                            Start("服务",name,image);
                        }
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception){report.Skipped++;}
                }
            }
        }
        static void Release(object value)
        {
            if(value!=null && Marshal.IsComObject(value))Marshal.ReleaseComObject(value);
        }
        void Attempt(Action read)
        {
            token.ThrowIfCancellationRequested();
            try{read();}
            catch(OperationCanceledException){throw;}
            catch(Exception){report.Skipped++;}
        }
        void Tasks()
        {
            dynamic service=null,root=null;
            try
            {
                service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));
                service.Connect();
                root=service.GetFolder("\\");
                TaskFolder(root,0);
            }
            finally{Release(root);Release(service);}
        }
        int jobsLeft=1024,foldersLeft=128;
        void TaskFolder(dynamic folder,int depth)
        {
            if(depth>4){report.Skipped++;return;}
            dynamic tasks=null,children=null;
            try
            {
                tasks=folder.GetTasks(1);
                int count=tasks.Count;
                for(int i=1;i<=count;i++)
                {
                    if(--jobsLeft<0){report.Skipped++;return;}
                    int index=i;
                    Attempt(delegate{
                        dynamic task=null,definition=null,actions=null;
                        try{
                            task=tasks.Item(index);
                            definition=task.Definition;actions=definition.Actions;
                            int total=actions.Count;
                            for(int k=1;k<=total && k<=32;k++)
                            {
                                dynamic action=null;
                                try{
                                    action=actions.Item(k);
                                    if((int)action.Type==0)Start("计划任务",(string)task.Path,(string)action.Path);
                                }finally{Release(action);}
                            }
                        }finally{Release(actions);Release(definition);Release(task);}
                    });
                }
                children=folder.GetFolders(0);
                count=children.Count;
                for(int i=1;i<=count;i++)
                {
                    if(--foldersLeft<0 || jobsLeft<=0){report.Skipped++;return;}
                    int index=i;
                    Attempt(delegate{
                        dynamic child=null;
                        try{
                            child=children.Item(index);
                            if(depth!=0 || !Same.Equals((string)child.Name,"Microsoft"))TaskFolder(child,depth+1);
                        }finally{Release(child);}
                    });
                }
            }
            finally{Release(children);Release(tasks);}
        }
        internal void Shortcuts(IEnumerable<string> paths)
        {
            int remaining=3000;
            foreach(var root in paths.Where(UpgradeBackup.LocalSyntax).Distinct(Same))
            {
                token.ThrowIfCancellationRequested();
                var queue=new Queue<Tuple<string,int>>();
                queue.Enqueue(Tuple.Create(root,0));
                while(queue.Count>0)
                {
                    var pair=queue.Dequeue();
                    if(SafeStore.IsProtected(pair.Item1))continue;
                    try{
                        UpgradeBackup.RequireLocal(pair.Item1,true);
                        foreach(var info in new DirectoryInfo(pair.Item1).EnumerateFileSystemInfos())
                        {
                            token.ThrowIfCancellationRequested();
                            if(--remaining<0){report.Skipped++;return;}
                            if((info.Attributes&(FileAttributes.Offline|FileAttributes.ReparsePoint))!=0 ||
                                !UpgradeBackup.LocalSyntax(info.FullName) || SafeStore.IsProtected(info.FullName))continue;
                            if(info is DirectoryInfo)
                            {
                                if(pair.Item2<2 && (pair.Item2!=0 || labels.Contains(info.Name) ||
                                    Same.Equals(info.Name,"Programs") || candidates.Any(c=>c.StartsWith(info.Name+"\\",StringComparison.OrdinalIgnoreCase))))
                                    queue.Enqueue(Tuple.Create(info.FullName,pair.Item2+1));
                            }
                            else if(Same.Equals(info.Extension,".lnk") && labels.Contains(Path.GetFileNameWithoutExtension(info.Name)))
                                Evidence("快捷方式    ·    仅名称相同",info.FullName);
                        }
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception){report.Skipped++;}
                }
            }
        }
        internal void Read()
        {
            if(candidates.Length==0)return;
            Attempt(()=>Keys(new HistoryProbe()));
            Attempt(Services);
            Attempt(Tasks);
            Attempt(()=>Shortcuts(new[]{Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.CommonDesktopDirectory,
                Environment.SpecialFolder.Programs,Environment.SpecialFolder.CommonPrograms}.Select(v=>Environment.GetFolderPath(v))));
        }
    }
}
