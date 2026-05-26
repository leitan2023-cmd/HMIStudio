using UnityEngine;
using HmiStudio.Data;

namespace HmiStudio.Ui.Controllers.ViewInterfaces
{
    public interface IAssetGridView
    {
        void ScrollToAsset(string guid);
        void RefreshVisibleItems();
        void ShowContextMenu(AssetEntry entry, Vector2 screenPosition);
    }
}
