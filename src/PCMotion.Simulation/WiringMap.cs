using System.Collections.Generic;
using System.Linq;
using PCMotion.Core.Io;

namespace PCMotion.Simulation
{
    public class WiringMap
    {
        readonly List<(OUTPUT From, INPUT To)> _links = new List<(OUTPUT From, INPUT To)>();

        public WiringMap()
        {
        }

        public WiringMap(IEnumerable<(OUTPUT From, INPUT To)> links)
        {
            _links.AddRange(links);
        }

        public IReadOnlyList<(OUTPUT From, INPUT To)> Links
        {
            get { return _links.ToArray(); }
        }

        public void Link(OUTPUT from, INPUT to)
        {
            _links.Add((from, to));
        }

        public bool TryGetInputs(OUTPUT from, out INPUT[] targets)
        {
            targets = _links.Where(l => l.From == from).Select(l => l.To).ToArray();
            return targets.Length > 0;
        }
    }
}
