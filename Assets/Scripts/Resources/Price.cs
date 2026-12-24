using System;
using UnityEngine;

namespace GameResources
{
    /// <summary>What the dungeon master wants for its work, in several resources at once.</summary>
    [Serializable]
    public struct Price
    {
        [Min(0)] public int Cardboard;
        [Min(0)] public int Iron;
        [Min(0)] public int Circuits;

        /// <summary>Resources in the order of the interface.</summary>
        public static readonly ResourceType[] Types = { ResourceType.Wood, ResourceType.Metal, ResourceType.Circuits };

        public Price(int cardboard, int iron = 0, int circuits = 0)
        {
            Cardboard = cardboard;
            Iron = iron;
            Circuits = circuits;
        }

        /// <summary>Amount of the resource with this index in Types.</summary>
        public int this[int index] => index == 0 ? Cardboard : index == 1 ? Iron : Circuits;

        public bool IsAffordable
        {
            get
            {
                for (int i = 0; i < Types.Length; i++)
                    if (CollectedResourcesManager.Instance.GetAmount(Types[i]) < this[i]) return false;
                return true;
            }
        }

        public static Price operator *(Price price, float share) =>
            new Price(Mathf.RoundToInt(price.Cardboard * share), Mathf.RoundToInt(price.Iron * share), Mathf.RoundToInt(price.Circuits * share));

        /// <summary>Takes everything or nothing.</summary>
        public bool TryPay()
        {
            if (!IsAffordable) return false;
            for (int i = 0; i < Types.Length; i++) CollectedResourcesManager.Instance.TrySpendResource(Types[i], this[i]);
            return true;
        }

        public void Give()
        {
            for (int i = 0; i < Types.Length; i++) CollectedResourcesManager.Instance.AddResource(Types[i], this[i]);
        }

        /// <summary>"160 картона, 40 железа" in the language of the player.</summary>
        public override string ToString()
        {
            string text = "";
            for (int i = 0; i < Types.Length; i++)
                if (this[i] > 0) text += (text == "" ? "" : ", ") + this[i] + " " + Loc.T(i == 0 ? "картона" : i == 1 ? "железа" : "электросхем");
            return text == "" ? Loc.T("даром") : text;
        }
    }
}
