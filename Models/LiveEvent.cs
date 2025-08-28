using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Text.Json.Serialization;

namespace CSDashboard.Models
{
    public class LiveEvent
    {
        public string Id { get; set; }
        public string Asset { get; set; }
        public double Lat { get; set; }
        public double Lon { get; set; }
        public int Severity { get; set; }

        // NEW: separate XAI fields
        public string XaiLime { get; set; }
        public string XaiShap { get; set; }

        // Optional combined summary (kept for tooltips, etc.)
        public string Xai { get; set; }

        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }
}

