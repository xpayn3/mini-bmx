namespace Runout.Game
{
    /// true while the mouse is over an in-ride panel (the tuning panel): the ride camera leaves the wheel / drag to it
    public static class UiPointer
    {
        public static bool over;
        /// true while a text / number box of an in-ride panel has the keyboard: the game's key shortcuts leave it alone
        public static bool typing
        {
            get
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                return TunePanel.Typing;
#else
                return false;
#endif
            }
        }
    }
}
