using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace CSDashboard.Models
{
    public class LimePerAssetRow
    {
        public string dstip { get; set; }
        public string top_features_by_lime { get; set; } // e.g. "feat: 0.12; feat2: 0.04"
    }
}

