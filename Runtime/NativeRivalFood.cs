using System;
using System.Collections.Generic;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    public sealed partial class NativeFoodMarket : IRivalFoodMarket
    {
        private RivalFoodCatalogue? rivalCatalogue;
        private LoadedNameImage? rivalNames;
        private bool RivalNamesChanged => LoadedNames != null && !ReferenceEquals(LoadedNames, rivalNames);
        private long unavailableRivalRevision;
        public string RivalUnavailable { get; private set; } = "";
        public long RivalRevision => RivalUnavailable.Length > 0 ? unavailableRivalRevision : rivalCatalogue?.MetadataRevision ?? 0;
        public void CloseRivals() { rivalReads.Clear(); rivalCatalogue?.Dispose(); rivalCatalogue=null; }
        private double nextRivalRefresh;
        private readonly Dictionary<string, FoodAlternativeObservation?> rivalReads = new Dictionary<string, FoodAlternativeObservation?>(StringComparer.Ordinal);
        private long rivalReadsMinute = long.MinValue, rivalReadsRevision = long.MinValue;
        private object? rivalReadsSave;
        public long RivalRefreshUnits { get; private set; }
        public long RivalDetailReads { get; private set; }
        public bool NeedsRivalRefresh(double minute) => RivalUnavailable.Length == 0
            && (rivalCatalogue == null || rivalCatalogue.RefreshPending || minute >= nextRivalRefresh || RivalNamesChanged);
        public void ContinueRivalRefresh(double minute)
        {
            if (RivalUnavailable.Length > 0) return;
            rivalReads.Clear();
            try
            {
                if (rivalCatalogue == null) rivalCatalogue = new RivalFoodCatalogue(() => CurrentProductPolicy);
                if (!rivalCatalogue.RefreshPending) { rivalNames = LoadedNames ?? rivalNames; rivalCatalogue.BeginRefresh(controllers); }
                RivalRefreshUnits++;
                if (rivalCatalogue.ContinueRefresh(rivalSettings.RivalReadsPerUnit))
                    nextRivalRefresh = minute + rivalSettings.RivalRefreshGameMinutes;
            }
            catch (Exception error)
            {
                unavailableRivalRevision = (rivalCatalogue?.MetadataRevision ?? 0) + 1;
                RivalUnavailable = error.GetType().Name + ": " + error.Message;
                try { rivalCatalogue?.Dispose(); } catch (Exception) { }
                rivalCatalogue = null;
                try { rivalWarning?.Invoke("Rival food source unavailable for this city; player commerce and population continue: " + RivalUnavailable); }
                catch (Exception) { }
            }
        }
        public IEnumerable<FoodScope> RivalScopes => rivalCatalogue?.MetadataScopes ?? Array.Empty<FoodScope>();
        public bool IsRivalCandidate(FoodScope scope) => rivalCatalogue?.Candidate(scope.BusinessId, scope.PlaceId) == true;
        public bool RivalAtPlace(string place) => rivalCatalogue?.RivalAtPlace(place) == true;
        public FoodAlternativeObservation? ReadRival(string businessId)
        {
            if (rivalCatalogue == null || !rivalCatalogue.TryRivalPlace(businessId, out var place)) return null;
            var save = SaveGameManager.Current;
            if (save == null) return null;
            long minute = save.Day * 1440L + save.Hour * 60 + (long)save.Minute, revision = rivalCatalogue.MetadataRevision;
            if (minute != rivalReadsMinute || revision != rivalReadsRevision || !ReferenceEquals(save, rivalReadsSave))
            { rivalReads.Clear(); rivalReadsMinute = minute; rivalReadsRevision = revision; rivalReadsSave = save; }
            if (rivalReads.TryGetValue(businessId, out var known)) return known;
            RivalDetailReads++;
            var selected = rivalCatalogue.ReadSelected(new[] { place }).Businesses;
            var observation = selected.Count == 1 && selected[0].Id == businessId && selected[0].Kind == FoodAlternativeKind.Rival ? selected[0] : null;
            rivalReads[businessId] = observation;
            return observation;
        }
    }
}
