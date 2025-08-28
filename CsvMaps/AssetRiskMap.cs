using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CsvHelper.Configuration;
using CSDashboard.Models;

namespace CSDashboard.CsvMaps
{
    public sealed class AssetRiskMap : ClassMap<AssetRisk>
    {
        public AssetRiskMap()
        {
            Map(m => m.DstIP).Name("dstip");
            Map(m => m.TotalFlows).Name("total_flows");
            Map(m => m.HighRiskFlows).Name("high_risk_flows");
            Map(m => m.MeanAttackProb).Name("mean_attack_prob");
            Map(m => m.RiskScore).Name("risk_score");
            Map(m => m.TopFeatures).Name("top_features_by_mean_abs_shap");
        }
    }
}

