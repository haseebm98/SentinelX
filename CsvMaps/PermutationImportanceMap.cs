using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CsvHelper.Configuration;
using CSDashboard.Models;

namespace CSDashboard.CsvMaps
{
    public sealed class PermutationImportanceMap : ClassMap<PermutationImportance>
    {
        public PermutationImportanceMap()
        {
            Map(m => m.Feature).Name("feature");
            Map(m => m.ImportanceMean).Name("importance_mean");
        }
    }
}
