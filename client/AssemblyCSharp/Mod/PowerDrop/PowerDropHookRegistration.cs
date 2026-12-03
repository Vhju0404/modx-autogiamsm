namespace AutoGiamSM.ClientMod
{
    public static partial class ModHooks
    {
        static partial void InitializeAutomationModule()
        {
            RegisterAutomation(new PowerDropController());
        }
    }
}
