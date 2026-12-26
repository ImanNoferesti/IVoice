using System.Collections.Generic;
using UnityEngine;

[CreateAssetMenu(fileName="DefaultAlertPolicy", menuName="IVoice/Alert Policy (Default)")]
public class DefaultAlertPolicy : ScriptableObject, IAlertPolicy
{
    public AlertDecision Decide(IReadOnlyList<PanelStats> panels, bool speechMode,
                                int ringPanel, float outThresh, float onThresh,
                                float horizonSec, float t0Now, float lastAlertT0,
                                float cooldownSec, float activationDelaySec,
                                bool paused)
    {
        bool armed = t0Now >= Mathf.Max(activationDelaySec, horizonSec);
        bool cooled = (lastAlertT0 < 0f) || ((t0Now - lastAlertT0) >= Mathf.Max(cooldownSec, horizonSec));
        if (!armed || !cooled) return new AlertDecision(AlertKind.None, -1, 0);

        // 1) Outside alerts
        int win = -1; float bestOut=-1f; float wAbove=0, wBelow=0; int bestPri=int.MaxValue;
        for (int i=0;i<panels.Count;i++){
            var p = panels[i];
            if (!p.AlertEnabled) continue;
            if (float.IsNaN(p.OutsideRatio01) || p.OutsideRatio01 < outThresh) continue;

            bool better=false;
            if (speechMode){
                if (p.Priority < bestPri) better=true;
                else if (p.Priority==bestPri)
                    better = (i==ringPanel && win!=ringPanel) || (win!=ringPanel && (win<0 || i<win));
            } else {
                if (p.OutsideRatio01 > bestOut || (Mathf.Approximately(p.OutsideRatio01,bestOut) && (win<0 || i<win)))
                    better=true;
            }
            if (better){ win=i; bestOut=p.OutsideRatio01; wAbove=p.PctAbove01; wBelow=p.PctBelow01; bestPri=p.Priority; }
        }
        if (win>=0){
            bool high = wAbove >= wBelow;
            return new AlertDecision(high?AlertKind.TooHigh:AlertKind.TooLow, win, Mathf.Clamp01(bestOut));
        }

        // 2) Praise
        int pr=-1; float bestIn=-1f; bestPri=int.MaxValue;
        for (int i=0;i<panels.Count;i++){
            var p = panels[i];
            if (!p.PraiseEnabled) continue;
            if (float.IsNaN(p.InsideRatio01) || p.InsideRatio01 < onThresh) continue;

            bool better=false;
            if (speechMode){
                if (p.Priority < bestPri) better=true;
                else if (p.Priority==bestPri)
                    better = (i==ringPanel && pr!=ringPanel) || (pr!=ringPanel && (pr<0 || i<pr));
            } else {
                if (p.InsideRatio01 > bestIn || (Mathf.Approximately(p.InsideRatio01,bestIn) && (pr<0 || i<pr)))
                    better=true;
            }
            if (better){ pr=i; bestIn=p.InsideRatio01; bestPri=p.Priority; }
        }
        if (pr>=0) return new AlertDecision(AlertKind.Praise, pr, Mathf.Clamp01(bestIn));

        return new AlertDecision(AlertKind.None, -1, 0);
    }
}
