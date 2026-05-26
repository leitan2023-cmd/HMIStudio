using UnityEngine;
using HmiStudio.Data;

namespace HmiStudio.Ui.Services
{
    public interface IPrefabService
    {
        GameObject Instantiate(string assetPath, Vector3 position);
        bool CanApplyTo(AssetEntry asset, GameObject target);
        void ApplyAsset(AssetEntry asset, GameObject target);
    }
}
