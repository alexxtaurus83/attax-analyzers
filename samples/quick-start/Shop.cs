using System;
using System.Collections.Generic;
using System.Linq;

namespace Demo.Core
{
    // TEAM003: core code knows about the screen.
    public class PriceService
    {
        private readonly Demo.Ui.ShopScreen _screen = new Demo.Ui.ShopScreen();

        // TEAM001: the clock is read directly, so no test can move it.
        public bool IsSaleOpen() => DateTime.Now.Hour < 12;

        // Allowed, with a reason next to it.
        public string Stamp() => DateTime.Now.ToString("O"); // attax-analyzer: allow TEAM001 only a log line
    }

    public class SystemClock
    {
        // Not reported: SystemClock is named in "except".
        public DateTime Now => DateTime.Now;
    }
}

namespace Demo.Ui
{
    public class ShopScreen
    {
        private readonly List<int> _prices = new List<int>();

        // TEAM002: a new list on every frame.
        public void Update() => _prices.Where(p => p > 0).ToList();

        // Not reported: the rule looks only at Update.
        public void Open() => _prices.OrderBy(p => p).ToList();
    }
}

namespace Demo.Saves
{
    public interface ISaved { }

    // TEAM004: the name must end with Save.
    public class PlayerData : ISaved { }

    public class ShopSave : ISaved { }
}
