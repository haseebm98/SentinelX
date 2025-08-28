using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CsvHelper.Configuration;
using CSDashboard.Models;

namespace CSDashboard.CsvMaps
{
    public sealed class AlePointMap : ClassMap<AlePoint>
    {
        public AlePointMap()
        {
            Map(m => m.Feature).Name("feature");
            Map(m => m.Center).Name("center");
            Map(m => m.Ale).Name("ale");
        }
    }
}
