using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace CSDashboard.Models
{
    public class AssetRisk
    {
        public string DstIP { get; set; }                 // dstip
        public int TotalFlows { get; set; }               // total_flows
        public int HighRiskFlows { get; set; }            // high_risk_flows
        public double MeanAttackProb { get; set; }        // mean_attack_prob (0..1)
        public double RiskScore { get; set; }             // risk_score (0..100)
        public string TopFeatures { get; set; }           // top_features_by_mean_abs_shap
    }
}