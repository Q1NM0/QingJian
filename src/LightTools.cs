using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace QingJian
{
    internal sealed partial class LightHome
    {
        internal static Action<Form> PrepareTool=null;
        internal class ToolDialog : Form
        {
            protected override bool ShowWithoutActivation {get{return SafeStore.TestRoot!=null && PrepareTool!=null;}}
        }
        void PrepareDialog(Form form)
        {
            if(SafeStore.TestRoot!=null && PrepareTool!=null)PrepareTool(form);
        }
        bool modalTool;
        LibraryView library;
        bool InLibrary { get{return library!=null && library.Visible;} }
        void LayoutLibrary()
        {
            int w=Math.Min(ClientSize.Width-Px(44),Px(1120)),top=Px(68);
            library.Bounds=new Rectangle((ClientSize.Width-w)/2,top,w,ClientSize.Height-top-Px(12));
            library.ArrangeItems();
        }
        void ToggleLibrary()
        {
            bool show=!InLibrary;
            SuspendLayout();
            try{
                if(show && library==null){
                    library=new LibraryView(this){Visible=false,TabIndex=0};
                    Controls.Add(library);
                }
                foreach(string key in new[]{"Health","ScoreDetails","CheckReason","CleanHome","Disks","DriveUpdates","Snapshots"})
                    if(Controls.ContainsKey(key))Controls[key].Visible=!show;
                var toggle=Controls["ModeSwitch"];
                toggle.Text=toggle.AccessibleName=show?"返回首页":"全部工具";
                library.Visible=show;
                if(show){LayoutLibrary();library.RefreshView();}
                toggle.Focus();
                Invalidate(true);
            }finally{ResumeLayout();}
        }
        bool UseLightTool(ref string command)
        {
            if(!LightToolsEnabled)return false;
            if(command=="ModeSwitch"){ToggleLibrary();return true;}
            if(command!="Disks" && command!="DiskTrend" && command!="DiskNotice" &&
                command!="History" && command!="Search")return false;
            modalTool=true;
            try
            {
                if(command=="Search")command=FindTool();
                if(command==null)return true;
                string id=command;
                if(id=="DiskNotice")id="Disks";
                if(id!="Disks" && id!="DiskTrend" && id!="History")return false;
                if(command!="DiskNotice"){
                    var recent=library==null?Desktop.ReadRecent(Desktop.ToolCatalog()):library.recent;
                    Desktop.RememberTool(recent,id);
                }
                var more=ReadReport(id);
                if(more==null)return true;
                command=more=="Vault"?"OpenVault":more=="Space"?"OpenSpace":
                    more=="MapView"?"OpenMap":more=="Growth"?"OpenGrowth":more;
                return false;
            }
            catch(Exception ex)
            {
                MessageBox.Show(this,"打开工具时遇到问题。\n"+ex.GetBaseException().Message,"轻检",MessageBoxButtons.OK,MessageBoxIcon.Error);
                return true;
            }
            finally
            {
                modalTool=false;
                if(!IsDisposed && InLibrary && lastGroup==7)library.RefreshView();
                if(!IsDisposed && offer)BeginInvoke(new Action(ShowOffer));
            }
        }
        readonly bool LightToolsEnabled=DisplaySettings.ToolsEnabled;
        Color BodyInk {get{return dark?Color.FromArgb(237,246,249):Color.FromArgb(21,47,59);}}
        Color BodyMuted {get{return dark?Color.FromArgb(185,207,215):Color.FromArgb(88,109,121);}}
        Color TileFill {get{return dark?Color.FromArgb(27,44,56):Color.White;}}
        string FindTool()
        {
            var entries=(library==null?Desktop.ToolCatalog():library.entries).Concat(Desktop.HomeCommands()).ToArray();
            var area=Screen.FromControl(this).WorkingArea;
            using(var font=new Font("Microsoft YaHei UI",Math.Max(10,Px(14)),FontStyle.Regular,GraphicsUnit.Pixel))
            using(var dialog=new ToolDialog{Text="轻检  ·  搜索工具",StartPosition=FormStartPosition.CenterParent,
                BackColor=BackColor,ForeColor=BodyInk,Font=font,MinimizeBox=false,MaximizeBox=false,KeyPreview=true,
                ShowInTaskbar=false,FormBorderStyle=FormBorderStyle.FixedDialog,AutoScaleMode=AutoScaleMode.None,
                ClientSize=new Size(Math.Min(area.Width-24,Px(562)),Math.Min(area.Height-64,Px(478)))})
            {
                int w=dialog.ClientSize.Width,h=dialog.ClientSize.Height,p=Px(18);
                var query=new TextBox{Left=p,Top=p,Width=w-2*p,MaxLength=90,AccessibleName="搜索关键词",BackColor=TileFill,ForeColor=BodyInk};
                var list=new ListBox{Left=p,Top=Px(62),Width=w-2*p,Height=h-Px(159),BackColor=TileFill,
                    ForeColor=BodyInk,BorderStyle=BorderStyle.None,IntegralHeight=false,AccessibleName="匹配工具"};
                var hint=new Label{Left=p,Top=h-Px(86),Width=w-2*p,Height=Px(26),AutoEllipsis=true,ForeColor=BodyMuted};
                var accept=new Button{Text="打开",BackColor=solid,ForeColor=Color.White,FlatStyle=FlatStyle.Flat,
                    DialogResult=DialogResult.OK,Bounds=new Rectangle(w-p-Px(86),h-Px(52),Px(86),Px(35))};
                var close=new Button{Text="取消",FlatStyle=FlatStyle.Flat,DialogResult=DialogResult.Cancel,
                    Bounds=new Rectangle(w-p-Px(181),h-Px(52),Px(86),Px(35))};
                dialog.Controls.AddRange(new Control[]{query,list,hint,close,accept});
                dialog.AcceptButton=accept;dialog.CancelButton=close;
                Action filter=delegate{
                    list.BeginUpdate();
                    try{
                        list.Items.Clear();
                        list.Items.AddRange(entries.Where(t=>t.Match(query.Text))
                            .OrderByDescending(t=>t.Title.StartsWith(query.Text,StringComparison.OrdinalIgnoreCase)).ToArray());
                        accept.Enabled=list.Items.Count>0;
                        if(accept.Enabled)list.SelectedIndex=0;else hint.Text="没有匹配的工具，请试试其他关键词。";
                    }finally{list.EndUpdate();}
                };
                query.TextChanged+=delegate{filter();};
                query.KeyDown+=delegate(object s,KeyEventArgs e){
                    if((e.KeyCode==Keys.Down || e.KeyCode==Keys.Up) && list.Items.Count>0){
                        list.SelectedIndex=Math.Max(0,Math.Min(list.Items.Count-1,list.SelectedIndex+(e.KeyCode==Keys.Up?-1:1)));
                        e.SuppressKeyPress=true;
                    }
                };
                list.SelectedIndexChanged+=delegate{
                    var selected=list.SelectedItem as Desktop.ToolEntry;
                    if(selected!=null)hint.Text=selected.Detail;
                };
                list.MouseDoubleClick+=delegate(object s,MouseEventArgs e){if(list.IndexFromPoint(e.Location)>=0)accept.PerformClick();};
                filter();PrepareDialog(dialog);
                if(dialog.ShowDialog(this)!=DialogResult.OK || list.SelectedItem==null)return null;
                var tool=(Desktop.ToolEntry)list.SelectedItem;
                return tool.Id??tool.Command;
            }
        }
    }
}
