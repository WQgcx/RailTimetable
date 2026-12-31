using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

internal sealed class MapBatchDialog : Form
{
    private sealed class Interval
    {
        internal string A,B;
        public override string ToString() { return StationCatalog.GraphInterval(A,B); }
    }

    private readonly SmartRailGraph graph;
    private readonly Func<string,string,IEnumerable<MapBatchTarget>> find;
    private readonly Func<MapBatchTarget[],MapBatchRoutes> createPlanner;
    private readonly ComboBox interval=new ComboBox {Name="batchInterval",DropDownStyle=ComboBoxStyle.DropDownList,
        AutoSize=true,Anchor=AnchorStyles.Left|AnchorStyles.Right,Margin=new Padding(3,3,3,7)};
    private readonly DataGridView grid=new DataGridView {Name="batchTrains",AccessibleName="选择使用同一经由的车次区间",
        Dock=DockStyle.Fill,ReadOnly=true,RowHeadersVisible=false,MultiSelect=false,AllowUserToResizeRows=false,
        AllowUserToAddRows=false,AllowUserToDeleteRows=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,BorderStyle=BorderStyle.None,
        CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize};
    private readonly Label summary=new Label {Name="batchSummary",AutoSize=true,Anchor=AnchorStyles.Left};
    private readonly Button toggle=new Button {Name="batchToggleAll"};
    private readonly Button choose=new Button {Name="batchChooseRoute"};
    private bool filling;
    internal Dictionary<string,ReachabilityLeg> Edits {get;private set;}
    internal int SelectedCount {get;private set;}
    internal string From {get {return ((Interval)interval.SelectedItem).A;}}
    internal string To {get {return ((Interval)interval.SelectedItem).B;}}

    internal MapBatchDialog(Form owner,SmartRailGraph graph,IEnumerable<Tuple<string,string>> intervals,
        Func<string,string,IEnumerable<MapBatchTarget>> find,Func<MapBatchTarget[],MapBatchRoutes> createPlanner)
    {
        this.graph=graph; this.find=find; this.createPlanner=createPlanner;
        Text="批量选择区间经由"; Font=owner.Font;
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new Size(880,460); MinimumSize=new Size(620,350);
        ShowInTaskbar=false; MinimizeBox=false; StartPosition=FormStartPosition.CenterParent;
        TimetableStyle.WindowChrome(this);
        var root=new TableLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(14),ColumnCount=1,RowCount=4,AutoScroll=true};
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);
        var head=new TableLayoutPanel {Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        head.Controls.Add(new Label {Text="调整区间",AutoSize=true,Anchor=AnchorStyles.Left},0,0);
        head.Controls.Add(interval,1,0);root.Controls.Add(head,0,0);
        TimetableStyle.Input(interval); TimetableStyle.NativeCombo(interval);
        var bar=new TableLayoutPanel {AutoSize=true,Dock=DockStyle.Fill,RowCount=1,ColumnCount=2,Margin=Padding.Empty};
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.Controls.Add(summary,0,0);
        TimetableForm.ConfigureButton(toggle,"全选",false);
        bar.Controls.Add(toggle,1,0);root.Controls.Add(bar,0,1);
        root.Controls.Add(grid,0,2);TimetableStyle.Grid(grid);
        grid.RowTemplate.Height=Math.Max(30,Font.Height+12);
        grid.Columns.Add(new DataGridViewCheckBoxColumn {Name="include",HeaderText="选",AutoSizeMode=DataGridViewAutoSizeColumnMode.None,
            Width=Math.Max(38,Font.Height+16),SortMode=DataGridViewColumnSortMode.NotSortable});
        string[] labels={"车次","始发站","终到站","区间方向","匹配位置","日期 / 时刻"};
        string[] samples={"G8888/G8889","景德镇北","景德镇北","连云港 → 合肥南","时刻表第 11–12 站","2026-12-25 23:59"};
        int[] widths={125,95,95,160,165,175};
        for(int i=0;i<labels.Length;i++)
            grid.Columns.Add(new DataGridViewTextBoxColumn {HeaderText=labels[i],FillWeight=widths[i],
                MinimumWidth=TextRenderer.MeasureText(samples[i],Font).Width+10,SortMode=DataGridViewColumnSortMode.NotSortable});
        grid.CellMouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left && e.RowIndex>=0)ToggleRow(grid.Rows[e.RowIndex]);};
        grid.KeyDown+=(s,e)=>{
            if(e.KeyCode==Keys.Space && grid.CurrentRow!=null){ToggleRow(grid.CurrentRow);e.SuppressKeyPress=true;}
        };
        grid.CellValueChanged+=(s,e)=>{if(e.RowIndex>=0 && e.ColumnIndex==0 && !filling)UpdateCount();};
        toggle.Click+=(s,e)=>{
            bool on=SelectedCount!=grid.Rows.Count;
            filling=true;
            try {foreach(DataGridViewRow row in grid.Rows)row.Cells[0].Value=on;}
            finally {filling=false;}
            UpdateCount();
        };
        var buttons=new FlowLayoutPanel {AutoSize=true,WrapContents=false,Anchor=AnchorStyles.Right,Margin=new Padding(0,7,0,0)};
        var cancel=new Button {DialogResult=DialogResult.Cancel};
        TimetableForm.ConfigureButton(cancel,"取消",false);TimetableForm.ConfigureButton(choose,"选择共同经由…",true);
        buttons.Controls.Add(cancel);buttons.Controls.Add(choose);root.Controls.Add(buttons,0,3);CancelButton=cancel;
        choose.Click+=(s,e)=>ChooseRoute();
        TimetableStyle.Watch(this,()=>{BackColor=TimetableStyle.Paper;ForeColor=TimetableStyle.Ink;});
        var seen=new HashSet<Tuple<string,string>>();
        foreach(var pair in intervals)
        {
            if(!seen.Add(String.CompareOrdinal(pair.Item1,pair.Item2)<0 ? pair : Tuple.Create(pair.Item2,pair.Item1)))continue;
            interval.Items.Add(new Interval{A=pair.Item1,B=pair.Item2});
        }
        interval.SelectedIndexChanged+=(s,e)=>LoadTrains();
        if(interval.Items.Count>0)interval.SelectedIndex=0;
        Load+=(s,e)=>RouteListLayout.Fit(this,owner,root,grid);
    }

    private static void ToggleRow(DataGridViewRow row) {row.Cells[0].Value=!Equals(row.Cells[0].Value,true);}

    private static string Position(MapBatchTarget t)
    {
        if(t.Service!=null)
        {
            var sections=t.Sections;
            string stops="时刻表第 "+(sections[0].Index+1)+"–"+(sections.Last().Index+2)+" 站";
            if(t.Passages==null)return stops;
            var a=t.Passages[0];var b=t.Passages.Last();
            return stops+"（途经区间"+(a==null || b==null ? "" : "，起点序号 "+(a.Start+1)+"，终点序号 "+(b.End+1))+"）";
        }
        if(t.Added!=null)
        {
            string interval="已补 "+StationCatalog.GraphInterval(t.Added.From,t.Added.To);
            if(t.Passages==null)return interval;
            var span=t.Passages[0];
            return "节点 "+(span.Start+1)+"–"+(span.End+1)+"（"+interval+"）";
        }
        return "站表已知区间";
    }

    private void LoadTrains()
    {
        filling=true;
        try
        {
            grid.Rows.Clear();
            foreach(var t in find(From,To).OrderBy(t=>t.Missing==null?1:0)
                .ThenBy(t=>t.Train,StringComparer.Ordinal))
            {
                var service=t.Service; var missing=t.Missing;
                string origin=service==null ? missing.Origin : service.Origin;
                string destination=service==null ? missing.Destination : service.Destination;
                string when=(service==null?missing.Day:service.OriginDate).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+
                    (service==null?" 站表":" "+service.OriginDeparture);
                int idx=grid.Rows.Add(false,t.Train,
                    String.IsNullOrEmpty(origin)?"未公布":origin,String.IsNullOrEmpty(destination)?"未公布":destination,
                    StationCatalog.GraphInterval(t.From,t.To),Position(t),when);
                grid.Rows[idx].Tag=t;
                if(service!=null)
                    grid.Rows[idx].Cells[5].ToolTipText=Position(t)+"　"+
                        String.Join(" → ",new[]{t.Sections[0].From}.Concat(t.Sections.Select(p=>p.To)));
            }
        }
        finally {filling=false;}
        UpdateCount();
    }

    private void UpdateCount()
    {
        int total=grid.Rows.Count;
        SelectedCount=grid.Rows.Cast<DataGridViewRow>().Count(r=>Equals(r.Cells[0].Value,true));
        summary.Text=total==0 ? "未找到能确定运行方向的车次区间。" : "已勾选 "+SelectedCount+" / "+total+" 条车次区间";
        toggle.Enabled=total>0;toggle.Text=total>0 && SelectedCount==total ? "清空选择" : "全选";
        choose.Enabled=SelectedCount>0;
    }

    private void ChooseRoute()
    {
        var targets=grid.Rows.Cast<DataGridViewRow>().Where(r=>Equals(r.Cells[0].Value,true)).Select(r=>(MapBatchTarget)r.Tag).ToArray();
        if(targets.Length==0)return;
        var planner=createPlanner(targets);
        var issue=new MapRouteIssue {Key="batch",From=From,To=To,CanChoose=true,Minutes=-1,Candidates=planner.Suggestions(From,To),
            ExcludeJingjin=planner.ExcludeJingjin,
            Ban=targets.Aggregate(TrunkBan.None,(b,t)=>b|t.Ban),
                RequiresJinghu=targets.Any(t=>ParallelSection.RequiresJinghu(t.Train)),
            PreferPassenger=targets.All(t=>EmuCorridors.PreferPassenger(t.Train,t.Service==null ? t.Missing.Day : t.Service.OriginDate)),
            CheckDeparture=planner.DepartureProblem,
            ViaStops=planner.RequiredVia(From),
            Reason="为已勾选的 "+targets.Length+" 条车次区间选择共同经由。反向行驶的车次按相反站序应用。"+
                (targets.Any(t=>t.Missing!=null && t.Added==null && t.Passages==null && t.Missing.IsFull(t.From,t.To)) ?
                "补录全程将替换对应班次已补的分段。" : "")};
        using(var picker=new MapRouteDialog(this,graph,new[]{issue},new Dictionary<string,ReachabilityLeg>()))
        {
            picker.ConfigureBatch(StationCatalog.GraphInterval(From,To)+"　·　"+targets.Length+" 条车次区间",leg=>{
                Dictionary<string,ReachabilityLeg> scratch;
                return planner.Prepare(leg,out scratch);
            });
            if(picker.ShowDialog(this)!=DialogResult.OK)return;
            ReachabilityLeg selected;
            if(!picker.Selections.TryGetValue(issue.Key,out selected) || selected==null)return;
            Dictionary<string,ReachabilityLeg> edits;
            var error=planner.Confirm(selected,out edits);
            if(!String.IsNullOrEmpty(error)){summary.Text=error;return;}
            Edits=edits;
            DialogResult=DialogResult.OK;
        }
    }
}
