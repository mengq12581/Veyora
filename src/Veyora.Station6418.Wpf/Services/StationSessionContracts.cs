using System.Threading.Tasks;
using Veyora.Station6418.Wpf.Runtime;

namespace Veyora.Station6418.Wpf.Services
{
    public enum StationExecutionMode
    {
        SinglePart,
        Continuous,
        DualCarrier
    }

    public enum StationSessionState
    {
        NoProject,
        LoadingProject,
        Ready,
        Running,
        Stopping,
        Fault
    }

    public interface IStationDialogService
    {
        Task<bool> ConfirmRecipeSwitchAsync(StationRecipeCatalogItem currentRecipe, StationRecipeCatalogItem targetRecipe);
    }
}
