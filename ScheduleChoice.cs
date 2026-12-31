using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

// Show published schedules before selecting any online source or cache entry.
internal static class ScheduleChoice
{
    internal static List<RailRow> Pick(Form owner, string code, DateTime day, List<List<RailRow>> schedules)
    {
        using (var form=new Form {
            Text="选择同号列车 · "+code, Font=owner.Font, StartPosition=FormStartPosition.CenterParent,
            AutoScaleDimensions=new SizeF(96,96), AutoScaleMode=AutoScaleMode.Dpi,
            ShowInTaskbar=false, MinimizeBox=false, ClientSize=new Size(650,405), MinimumSize=new Size(470,350)
        }) {
            TimetableStyle.WindowChrome(form);
            var root=new TableLayoutPanel { Dock=DockStyle.Fill, Padding=new Padding(14), ColumnCount=1, RowCount=4 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent,40));
            root.RowStyles.Add(new RowStyle(SizeType.Percent,60));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            form.Controls.Add(root);
            var heading=new Label {
                Text=day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+" 始发的 "+code+" 有多份时刻表，请按始发、终到及停站选择。",
                Dock=DockStyle.Fill, AutoSize=true, Margin=new Padding(0,0,0,10)
            };
            var list=new ListBox { Name="schedules", AccessibleName="同号时刻表", Dock=DockStyle.Fill,
                IntegralHeight=false, HorizontalScrollbar=true, Margin=Padding.Empty, BorderStyle=BorderStyle.FixedSingle };
            foreach (var rows in schedules)
                list.Items.Add(rows[0].Train+"    "+rows[0].Station+" "+rows[0].Departure+" → "+
                    rows.Last().Station+" "+rows.Last().Arrival+"    "+rows.Count+" 站");
            var detail=new TextBox { Name="scheduleStops", ReadOnly=true, Multiline=true, WordWrap=true,
                Text="选中一趟列车可核对各站到发时刻。", AccessibleName="各站到发时刻", Dock=DockStyle.Fill,
                ScrollBars=ScrollBars.Vertical, Margin=new Padding(0,8,0,10), BorderStyle=BorderStyle.FixedSingle };
            var actions=new FlowLayoutPanel { AutoSize=true, Dock=DockStyle.Fill, FlowDirection=FlowDirection.RightToLeft,
                WrapContents=false, Margin=Padding.Empty };
            var open=new Button { Name="openSchedule", DialogResult=DialogResult.OK, Enabled=false };
            var cancel=new Button { DialogResult=DialogResult.Cancel };
            TimetableForm.ConfigureButton(open,"查看此车",true);
            TimetableForm.ConfigureButton(cancel,"取消",false);
            actions.Controls.AddRange(new Control[]{open,cancel});
            root.Controls.Add(heading,0,0);
            root.Controls.Add(list,0,1);
            root.Controls.Add(detail,0,2);
            root.Controls.Add(actions,0,3);
            TimetableStyle.Input(list);
            TimetableStyle.Input(detail);
            TimetableStyle.Watch(form,delegate { form.BackColor=TimetableStyle.Paper; form.ForeColor=TimetableStyle.Ink; });
            form.AcceptButton=open;
            form.CancelButton=cancel;
            list.SelectedIndex=-1;
            list.SelectedIndexChanged+=(s,e)=>{
                open.Enabled=list.SelectedIndex>=0;
                if (!open.Enabled) return;
                var rows=schedules[list.SelectedIndex];
                detail.Lines=rows.Select((r,i)=>(i+1)+"   "+r.Station+
                    (String.IsNullOrEmpty(r.Arrival)?"":"    到 "+r.Arrival)+
                    (String.IsNullOrEmpty(r.Departure)?"":"    开 "+r.Departure)).ToArray();
                detail.SelectionStart=0;
                detail.ScrollToCaret();
            };
            list.MouseDoubleClick+=(s,e)=>{
                if (e.Button==MouseButtons.Left && list.IndexFromPoint(e.Location)>=0) open.PerformClick();
            };
            return form.ShowDialog(owner)==DialogResult.OK && list.SelectedIndex>=0 ? schedules[list.SelectedIndex] : null;
        }
    }
}
