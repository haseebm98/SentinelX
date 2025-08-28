using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace CSDashboard.Models
{
    public class FeatureContribution
    {
        public string Feature { get; set; }
        public double Value { get; set; }   // store magnitude (absolute)
    }
}