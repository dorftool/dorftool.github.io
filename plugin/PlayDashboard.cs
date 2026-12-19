using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace PerfectSlotOnly
{
    public partial class PerfectSlotOnlyBase
    {
        private static readonly string[] QuestOrder = {"森林","村庄","农田","水域","铁路","混合","其他"};
        private static readonly string[] Headings = {"区域","进行中","完成","待封","已封","失败"};
        private static readonly string[] Ink = {"#D0DDDB","#D0DDDB","#82E3BD","#FFD787","#7ED4ED","#FF9E98"};
        private static readonly Text[,] Grid = new Text[9,6];
        private static Text Points, Stack, TimePlayed, TileCount, PerfectCount, Tasks, Flags, Best, RestartText, Hint;
        private const int TableY=244, RowHeight=23;
        private static Text Equity971,EquityParts,Cost971,AutoInterval,ScopeNote;
        private static Image TotalBand,FooterLine;
        private static int TableRows;
        private static long LastAutoStamp;
        private static int LastAutoCount;
        private static double AutoSeconds;
        private static float[] reserve971;
        private static double elapsed971;
        private static GameObject Details;
        private static int PanelMode;
        private static bool PanelHeld, RestartHeld;
        private static float NextPanelRefresh;
        private static bool AutoNext, ResumeAuto, NextLoading, NextSceneStarted;
        private static float CountdownUntil, LoadDeadline;
        private static RewardSystem EndedRound;
        private static GameMode NextMode;
        private static TilePlacer PreviousPlacer;

        private static Text Label(string name, int x, int y, int w, int h, int size,
            string title="", bool detail=false, TextAnchor align=TextAnchor.MiddleLeft)
        {
            var label = CreateText(name,detail ? Details.transform : OverlayRoot.transform,
                new Vector2(x,-y),new Vector2(w,h),size);
            label.alignment = align;
            label.fontStyle = size>=18 ? FontStyle.Bold : FontStyle.Normal;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            label.text = title;
            return label;
        }

        private static Image Bar(string name,int x,int y,int w,int h,Color color,bool detail=false)
        {
            var go = new GameObject(name,typeof(RectTransform),typeof(Image));
            var rect = go.GetComponent<RectTransform>();
            rect.SetParent(detail ? Details.transform : OverlayRoot.transform,false);
            rect.pivot = rect.anchorMin = rect.anchorMax = Vector2.up;
            rect.anchoredPosition = new Vector2(x,-y);
            rect.sizeDelta = new Vector2(w,h);
            var image = go.GetComponent<Image>();
            image.raycastTarget = false;
            image.color = color;
            return image;
        }

        private static void BuildDashboard()
        {
            var bg = OverlayRoot.GetComponent<Image>();
            bg.color = new Color(.043f,.098f,.113f,.94f);
            bg.raycastTarget = false;
            Details = new GameObject("Round details",typeof(RectTransform));
            var rt = Details.GetComponent<RectTransform>();
            rt.SetParent(OverlayRoot.transform,false);
            rt.anchorMin = rt.anchorMax = rt.pivot = Vector2.up;
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(388,TableY+9*RowHeight+58);
            AccentImage = Bar("State",0,0,4,96,Color.white);
            StatusText = Label("Assist",16,6,118,24,16);
            AutoStatusText = Label("Play",134,6,110,24,16);
            RestartText = Label("Next",244,6,132,24,16,"",false,TextAnchor.MiddleRight);
            Points = Label("Points",16,32,218,36,25);
            Stack = Label("Stack",236,32,140,36,22,"",false,TextAnchor.MiddleRight);
            DeploymentVersionText = Label("Decision",16,69,254,22,14);
            Hint = Label("Mode",268,69,108,22,14,"",false,TextAnchor.MiddleRight);
            Color divider = new Color(.6f,.83f,.8f,.23f);
            Bar("Rule",16,96,356,1,divider,true);
            Bar("ReserveBand",10,102,368,36,new Color(.24f,.68f,.58f,.16f),true);
            Equity971=Label("Estimated",16,102,160,36,18,"",true);
            EquityParts=Label("Rewards",178,102,194,36,15,"",true,TextAnchor.MiddleRight);
            TimePlayed = Label("Time",16,144,154,23,15,"",true);
            TileCount = Label("Tiles",174,144,198,23,15,"",true,TextAnchor.MiddleRight);
            PerfectCount = Label("Perfect",16,168,356,24,16,"",true);
            Tasks = Label("Tasks",16,192,168,23,15,"",true);
            Flags = Label("Flags",194,192,178,23,15,"",true,TextAnchor.MiddleRight);
            Best = Label("Record",16,216,356,22,14,"",true);
            Bar("Headers",10,TableY,368,RowHeight,new Color(.39f,.65f,.63f,.19f),true);
            TotalBand=Bar("TotalBand",10,TableY+6*RowHeight,368,RowHeight,new Color(.39f,.65f,.63f,.12f),true);
            for (int i=0;i<9;i++)
                for (int j=0;j<6;j++)
                    Grid[i,j]=Label("Cell"+i+j,14+j*60,TableY+i*RowHeight,60,RowHeight,15,
                        i==0 ? $"<color={Ink[j]}>{Headings[j]}</color>" : "",true,TextAnchor.MiddleCenter);
            ScopeNote=Label("Scope",16,0,356,21,13,"<color=#AEC4C6>完成、已封、失败从本次载入起统计</color>",true);
            FooterLine=Bar("FooterRule",16,0,356,1,divider,true);
            Cost971=Label("Timing",16,0,170,24,15,"",true);
            AutoInterval=Label("Interval",188,0,184,24,15,"",true,TextAnchor.MiddleRight);
            TableRows=6;
            ApplyPanelMode();
            Instance?.Logger.LogInfo("Play dashboard: F7 layout, F8 auto, F9 next game");
        }

        private static void ApplyPanelMode()
        {
            if (OverlayRoot==null) return;
            OverlayRoot.SetActive(PanelMode!=2 && !NativeLoadingInProgress);
            Details.SetActive(PanelMode==0);
            LayoutDashboard();
            NextPanelRefresh=0;
        }

        private static void LayoutDashboard()
        {
            // TableRows includes the total, but not the heading.
            int bottom=TableY+(TableRows+1)*RowHeight;
            TotalBand.rectTransform.anchoredPosition=new Vector2(10,-(bottom-RowHeight));
            ScopeNote.rectTransform.anchoredPosition=new Vector2(16,-(bottom+2));
            FooterLine.rectTransform.anchoredPosition=new Vector2(16,-(bottom+25));
            Cost971.rectTransform.anchoredPosition=new Vector2(16,-(bottom+28));
            AutoInterval.rectTransform.anchoredPosition=new Vector2(188,-(bottom+28));
            var rect=OverlayRoot.GetComponent<RectTransform>();
            rect.sizeDelta=new Vector2(388,PanelMode==0 ? bottom+58 : 96);
            var parent = rect.parent as RectTransform;
            if (parent!=null && parent.rect.width>0 && parent.rect.height>0)
                rect.localScale=Vector3.one*Mathf.Min(1f,Mathf.Min(parent.rect.width/428f,parent.rect.height/(rect.sizeDelta.y+40f)));
        }

        private static void DrawQuestRows(Dictionary<string,QuestTypeStats> rows, QuestTypeStats total)
        {
            if (PanelMode!=0 || Grid[0,0]==null) return;
            int i=0;
            for (int row=1;row<=8;row++)
            {
                string name=row==8 ? "合计" : QuestOrder[row-1];
                QuestTypeStats q;
                if(row==8) q=total;
                else if(!rows.TryGetValue(name,out q)) q=new QuestTypeStats();
                if(row>=6 && row<8 && q.Pending+q.Completed+q.PendingClosure+q.Closed+q.Failed==0)continue;
                ++i;
                Grid[i,0].text = row==8 ? name : $"<color={GetQuestTypeColor(name)}>{name}</color>";
                int[] values = {q.Pending,q.Completed,q.PendingClosure,q.Closed,q.Failed};
                for(int j=1;j<=5;j++)
                    Grid[i,j].text = values[j-1]==0 ? "<color=#708B8E>–</color>" :
                        $"<color={Ink[j]}>{values[j-1]}</color>";
            }
            if(TableRows!=i) { TableRows=i; LayoutDashboard(); }
            while(++i<=8)for(int j=0;j<6;j++)Grid[i,j].text="";
        }

        private static void UpdateStatusText()
        {
            if (StatusText==null) return;
            StatusText.text = IsEnabled ? "<color=#8BE8C7>G  辅助开启</color>" : "<color=#B2C6CB>G  辅助关闭</color>";
            AccentImage.color = IsEnabled ? new Color(.46f,.88f,.75f) : new Color(.56f,.64f,.67f);
        }

        private static void UpdateAutoStatusText()
        {
            if (AutoStatusText==null) return;
            AutoStatusText.text = !AutoPlacementEnabled ? "F8  手动" :
                AutoPlacementPreparing ? "<color=#8BE8C7>F8  落子中</color>" : "<color=#8BE8C7>F8  自动</color>";
            RestartText.text = CountdownUntil>0 ?
                $"<color=#FFD787>F9  取消 {Mathf.Max(0,Mathf.CeilToInt(CountdownUntil-Time.unscaledTime))}s</color>" :
                AutoNext ? "<color=#8BE8C7>F9  连局开</color>" : "<color=#B2C6CB>F9  连局关</color>";
        }

        private static void UpdateDeploymentVersionText()
        {
            if (DeploymentVersionText==null) return;
            string policy = using7 && id5!=null ? Labels91[Mode91] : using7 ? "加载中" : "模型未就绪";
            if (IsEnabled && used6 && !used7)
                policy = $"<color=#FFCA84>{ModelName}  备用</color>";
            else if (IsEnabled && !V3Fallback && V3!=null && !using7)
                policy = V3.Generation + "  备用";
            DeploymentVersionText.text = $"<color=#A9C3C4>V9.4   F10</color>   {policy}";
        }

        private static void RefreshPlayPanel()
        {
            if (Time.unscaledTime<NextPanelRefresh) return;
            NextPanelRefresh=Time.unscaledTime+.4f;
            try
            {
                if (PanelMode!=2)
                {
                    CreateOverlay();
                    if(OverlayRoot!=null && !OverlayRoot.activeSelf) ApplyPanelMode();
                    UpdateStatusText();
                    UpdateDeploymentVersionText();
                    UpdateAutoStatusText();
                    if(CachedRewardSystem==null) GetCurrentScore();
                    DrawRound(CachedRewardSystem);
                }
                // Keep closure tracking independent of layout and menu visibility.
                if (!GameOverLogged) UpdateQuestStatsPanel();
            }
            catch(Exception e) { ReportStrategyException(e); }
        }

        private static void DrawRound(RewardSystem r)
        {
            if (r==null || Points==null) return;
            SessionBestGameScore = Math.Max(SessionBestGameScore,r.Score);
            Points.text = $"<color=#B6CACC>积分</color>  {r.Score:N0}";
            int left = GetCurrentStackHeight();
            string color = left<10 ? "#FFAF8C" : "#8BE8C7";
            Stack.text = left<0 ? "余牌  –" : $"余牌  <color={color}>{left}</color>";
            Hint.text = GameOverLogged ? "本局结束" : PanelMode==0 ? "F7  精简" : "F7  隐藏";
            if (PanelMode!=0) return;
            int minutes = Mathf.FloorToInt(r.Playtime/60f);
            TimePlayed.text = $"已进行  {minutes/60}:{minutes%60:00}";
            var ui = IngameUi.Instance;
            int count = ui!=null && ui.world!=null ? ui.world.TotalTileCount : r.PlacedTileCount;
            TileCount.text = $"已放置  {count:N0} 块";
            int surrounded = r.SurroundedTilesCount;
            string ratio = surrounded>0 ? $"   ({(float)r.PerfectPlacementCount/surrounded*100f:0.0}%)" : "";
            PerfectCount.text = $"已完美拼接  <color=#8BE8C7>{r.PerfectPlacementCount:N0}{ratio}</color>";
            Tasks.text = $"本局完成任务  {r.Level}";
            Flags.text = $"本局收旗  <color=#FFD787>{r.QuestFulfilledCount-r.Level}</color>";
            Best.text = $"<color=#ACC2C4>本次最高分  {SessionBestGameScore:N0}      等效手牌按未来 50 手估算</color>";
            bool ready=reserve971!=null && IsEnabled && SegmentMode && used7 && left>0 && !GameOverLogged;
            Equity971.text=ready ? $"等效手牌  <color=#8BE8C7>{left+reserve971[0]+reserve971[1]:0.0}</color>" : "等效手牌  —";
            EquityParts.text=ready ? $"任务 +{reserve971[0]:0.0}    <color=#FFD787>封旗 +{reserve971[1]:0.0}</color>" : "";
            Cost971.text=IsEnabled && elapsed971>0 ? $"推荐耗时  {elapsed971:0} ms" : "推荐耗时  —";
            AutoInterval.text=AutoPlacementEnabled && AutoSeconds>0 ? $"落子间隔  {AutoSeconds:0.00} 秒" : "落子间隔  —";
        }

        private static void RefreshSlotsAfterToggle()
        {
            try { CachedTilePlacer?.UpdateTileSlotValidity(); }
            catch(Exception e) { ReportStrategyException(e); }
        }

        private static void PollPanelKeys()
        {
            if (!Application.isFocused) { PanelHeld=RestartHeld=ModeHeld91=false; return; }
            bool change = Input.GetKey(KeyCode.F10);
            if(change && !ModeHeld91 && !NativeLoadingInProgress && using7 && id5!=null)
            {
                if(AutoPlacementEnabled) SetAutoPlacement(false,"policy_change");
                ResumeAuto=false;
                Mode91=(Mode91+1)%(id5.StartsWith("93-")?Modes91.Length:4);
                CurrentRecommendation=null;
                LastRecommendationLogSignature=null;
                WriteSessionEvent("policy_change","\"mode\":"+JsonString(Modes91[Mode91]));
                if(IsEnabled && !GameOverLogged) RefreshSlotsAfterToggle();
                UpdateDeploymentVersionText();
            }
            ModeHeld91=change;
            bool panel = Input.GetKey(KeyCode.F7);
            bool restart = Input.GetKey(KeyCode.F9);
            if (panel && !PanelHeld)
            {
                PanelMode = (PanelMode+1)%3;
                ApplyPanelMode();
            }
            if (restart && !RestartHeld && !NativeLoadingInProgress && (CachedTilePlacer!=null || GameOverLogged))
            {
                AutoNext=!AutoNext;
                if (!AutoNext) { CancelCountdown(); ResumeAuto=false; }
                else if(GameOverLogged && CachedRewardSystem!=null && CachedRewardSystem.IsGameOver)
                    ScheduleNext(CachedRewardSystem);
                UpdateAutoStatusText();
                WriteSessionEvent("auto_next_toggle",AutoNext ? "\"enabled\":true" : "\"enabled\":false");
            }
            PanelHeld=panel;
            RestartHeld=restart;
        }

        private static void CancelCountdown()
        {
            CountdownUntil=0;
            EndedRound=null;
        }

        private static void ScheduleNext(RewardSystem r)
        {
            if (NextLoading || GameSession.Instance==null || !r.IsGameOver) return;
            var mode=GameSession.Instance.GameMode;
            if(mode==null || mode.id==GameModeId.Tutorial || mode.id==GameModeId.Creative) return;
            NextMode=mode;
            EndedRound=r;
            CountdownUntil=Time.unscaledTime+5f;
            WriteSessionEvent("auto_next_countdown","\"seconds\":5");
        }

        private static void HandleRoundEnd(RewardSystem r,bool natural)
        {
            ResumeAuto=AutoPlacementEnabled;
            SetAutoPlacement(false,"game_over");
            if (AutoNext && natural) ScheduleNext(r);
            UpdateAutoStatusText();
            try { DrawRound(r); }
            catch(Exception e) { ReportStrategyException(e); }
        }

        private static void ProcessNextRound()
        {
            if (!NextLoading && CountdownUntil<=0) return;
            try
            {
                if (NextLoading)
                {
                    if (Time.unscaledTime>LoadDeadline)
                    {
                        NextLoading=ResumeAuto=false;
                        WriteSessionEvent("auto_next_timeout");
                    }
                    else if (NextSceneStarted && IsPlayableGameReady() && CachedTilePlacer!=PreviousPlacer &&
                             GameSession.Instance!=null && GameSession.Instance.GameMode==NextMode &&
                             GetCurrentPlacedTileCount()==0 && CachedRewardSystem!=null &&
                             !CachedRewardSystem.IsGameOver)
                    {
                        NextLoading=GameOverLogged=false;
                        SessionRound++;
                        if (ResumeAuto && AutoNext) SetAutoPlacement(true,"next_round");
                        ResumeAuto=false;
                        WriteSessionEvent("auto_next_ready");
                    }
                    return;
                }
                if (!AutoNext || !GameOverLogged || EndedRound==null || !EndedRound.IsGameOver ||
                    CachedRewardSystem!=EndedRound || NativeLoadingInProgress ||
                    GameSession.Instance==null || GameSession.Instance.GameMode!=NextMode)
                {
                    CancelCountdown();
                    UpdateAutoStatusText();
                    return;
                }
                UpdateAutoStatusText();
                if (Time.unscaledTime<CountdownUntil) return;
                CancelCountdown();
                var initiator=GetSaveGameLoadingInitiator();
                if (initiator==null) throw new InvalidOperationException("New-game action unavailable");
                PreviousPlacer=CachedTilePlacer;
                NextLoading=true;
                NextSceneStarted=false;
                LoadDeadline=Time.unscaledTime+90f;
                initiator.SetSelectedGameMode(NextMode);
                WriteSessionEvent("auto_next_requested","\"mode\":"+JsonString(NextMode.id.ToString()));
                initiator.NewGameInSelectedGameMode();
            }
            catch(Exception e)
            {
                CancelCountdown();
                NextLoading=ResumeAuto=false;
                UpdateAutoStatusText();
                WriteSessionEvent("auto_next_error","\"message\":"+JsonString(e.Message));
                Instance?.Logger.LogWarning("New game failed: "+e.Message);
            }
        }
    }
}
