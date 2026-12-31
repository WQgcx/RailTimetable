using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// A quote belongs to one run in this map and one dated, directed segment.
// No remote fare requests, persistent fare tables or train number overrides.
internal sealed class RouteFares
{
    internal const int IntercitySecond=545, IntercityFirst=880;
    internal ReachabilityService Service;

    internal sealed class Question
    {
        internal string Key, Train, Ends, Segment, Departure;
        internal int[] Prices;
        internal string[] Labels;
        internal int Selected;
    }
    internal readonly List<Question> Questions=new List<Question>();
    private readonly Dictionary<string,int> answers;
    internal RouteFares(Dictionary<string,int> confirmed)
    { answers=confirmed; }

    private static string Price(int amount)
    { return (amount/10m).ToString("0.#",CultureInfo.InvariantCulture); }

    private int Read(RailRow a,RailRow b,int[] amounts,string[] labels)
    {
        var date=Service.OriginDate.AddDays(a.DepartureDay);
        string key=Service.Key+"\n"+date.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+"\n"+a.Station+"\n"+b.Station;
        int value;
        if(!answers.TryGetValue(key,out value) || !amounts.Contains(value))value=0;
        Questions.Add(new Question {
            Key=key, Train=Service.Train, Ends=Service.Origin+" → "+Service.Destination,
            Segment=a.Station+" → "+b.Station,
            Departure=date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+" "+(a.Departure??"").Split(' ')[0],
            Prices=new[]{0}.Concat(amounts).ToArray(),
            Labels=new[]{"未核对 / 不匹配"}.Concat(labels).ToArray(),
            Selected=Array.IndexOf(amounts,value)+1
        });
        return value;
    }

    internal int HardSeat(RailRow a,RailRow b,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var values=new[]{435,465,545,625,645,780,810,930,980}
            .Where(n=>JinghaFares.Line(a.Station,b.Station,n)!=null).ToArray();
        if(values.Length==0)return 0;
        return Read(a,b,values,values.Select(n=>"硬座 "+Price(n)+" 元").ToArray());
    }

    internal int JingjinSecondSeat(RailRow a,RailRow b,bool timeFits,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool west=a.Station=="天津西" || b.Station=="天津西";
        var amounts=new List<int>();
        var labels=new List<string>();
        if(timeFits) {
            amounts.Add(IntercitySecond);
            labels.Add("二等 "+Price(IntercitySecond)+" / 一等 "+Price(IntercityFirst)+" 元");
        }
        if(!Service.ExcludeJingjin) {
            amounts.Add(west?810:920);
            labels.Add(west?"二等 81 / 一等 129 元":"二等 92 / 一等 147 元");
        }
        return amounts.Count==0 ? 0 : Read(a,b,amounts.ToArray(),labels.ToArray());
    }
}

internal sealed class PublishedFareDialog : Form
{
    internal readonly Dictionary<string,int> Answers=new Dictionary<string,int>();

    internal PublishedFareDialog(Form owner,IList<RouteFares.Question> questions)
    {
        Text="核对公布票价";
        TimetableStyle.WindowChrome(this);
        Font=owner.Font;
        StartPosition=FormStartPosition.CenterParent;
        AutoScaleDimensions=new SizeF(96,96);
        AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new Size(965,426);
        MinimumSize=new Size(700,360);
        var panel=new TableLayoutPanel { Dock=DockStyle.Fill,Padding=new Padding(14),RowCount=4,ColumnCount=1 };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(panel);
        var note=new Label { AutoSize=true,Dock=DockStyle.Fill,Margin=new Padding(0,0,0,10),
            Text="按区间出发日核对成人公布票价。京津两种席别须同时相符。折扣票价或不确定时请留空。\r\n只影响当前地图的自动经由，手动选定的路径优先。选择“未核对 / 不匹配”可取消票价依据。" };
        panel.Controls.Add(note,0,0);
        var filter=new FlowLayoutPanel { Dock=DockStyle.Fill,AutoSize=true,Margin=new Padding(0,0,0,8),WrapContents=false };
        var keyword=new TextBox { Width=230,AccessibleName="筛选车次或站名" };
        TimetableStyle.Input(keyword);
        var count=new Label { AutoSize=true,Anchor=AnchorStyles.Left,Margin=new Padding(12,0,0,0) };
        filter.Controls.Add(new Label { Text="车次或站名",AutoSize=true,Anchor=AnchorStyles.Left });
        filter.Controls.Add(keyword);
        filter.Controls.Add(count);
        panel.Controls.Add(filter,0,1);
        var grid=new DataGridView { Dock=DockStyle.Fill,RowHeadersVisible=false,AllowUserToAddRows=false,
            AllowUserToDeleteRows=false,AllowUserToResizeRows=false,MultiSelect=false,Margin=Padding.Empty,
            AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,EditMode=DataGridViewEditMode.EditOnEnter,
            ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize };
        TimetableStyle.Grid(grid);
        grid.RowTemplate.Height=Math.Max(34,Font.Height+14);
        var labels=new[]{"车次","始发 → 终到","区间出发时间","核价区间","成人公布票价"};
        var samples=new[]{"G1234/G1235","景德镇北 → 上海虹桥","2026-12-30 23:59","北京南 → 天津西","二等 54.5 / 一等 88 元"};
        for(int i=0;i<labels.Length;i++) {
            DataGridViewColumn c=i==4 ? (DataGridViewColumn)new DataGridViewComboBoxColumn() : new DataGridViewTextBoxColumn();
            c.HeaderText=labels[i];
            c.ReadOnly=i!=4;
            c.SortMode=DataGridViewColumnSortMode.NotSortable;
            c.MinimumWidth=TextRenderer.MeasureText(samples[i],Font).Width+(i==4?44:16);
            c.FillWeight=c.MinimumWidth;
            grid.Columns.Add(c);
        }
        foreach(var ask in questions) {
            int row=grid.Rows.Add(ask.Train,ask.Ends,ask.Departure,ask.Segment);
            var cell=(DataGridViewComboBoxCell)grid.Rows[row].Cells[4];
            cell.Items.AddRange(ask.Labels);
            cell.Value=ask.Labels[ask.Selected];
        }
        panel.Controls.Add(grid,0,2);
        count.Text="共 "+questions.Count+" 段";
        keyword.TextChanged+=(s,e)=>{
            string key=keyword.Text.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();
            grid.EndEdit();
            grid.CurrentCell=null;
            int visible=0;
            for(int i=0;i<questions.Count;i++) {
                var ask=questions[i];
                bool show=ask.Train.Contains(key) || ask.Ends.Contains(key) || ask.Segment.Contains(key);
                grid.Rows[i].Visible=show;
                if(show)visible++;
            }
            count.Text="显示 "+visible+" / "+questions.Count+" 段";
        };
        var buttons=new FlowLayoutPanel { AutoSize=true,Anchor=AnchorStyles.Right,WrapContents=false,Margin=new Padding(0,10,0,0) };
        var cancel=new Button { DialogResult=DialogResult.Cancel };
        var confirm=new Button();
        TimetableForm.ConfigureButton(cancel,"取消",false);
        TimetableForm.ConfigureButton(confirm,"应用到地图",true);
        cancel.Margin=new Padding(0,0,8,0);
        confirm.Margin=Padding.Empty;
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(confirm);
        panel.Controls.Add(buttons,0,3);
        CancelButton=cancel;
        confirm.Click+=(s,e)=>{
            if(!grid.EndEdit())return;
            Answers.Clear();
            for(int i=0;i<questions.Count;i++) {
                var ask=questions[i];
                int index=Array.IndexOf(ask.Labels,Convert.ToString(grid.Rows[i].Cells[4].Value));
                if(index>0)Answers[ask.Key]=ask.Prices[index];
            }
            DialogResult=DialogResult.OK;
        };
        TimetableStyle.Watch(this,delegate { BackColor=TimetableStyle.Paper; ForeColor=TimetableStyle.Ink; });
        TimetableGridLayout.ReserveRows(this,panel,grid,grid,2);
    }
}
