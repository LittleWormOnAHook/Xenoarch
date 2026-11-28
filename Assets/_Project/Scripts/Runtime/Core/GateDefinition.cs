using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.Core
{
    /// <summary>
    /// Phase 2 M4: a named gate (Resources/Gates). Call sites ask <see cref="RequirementGateService.Check"/> with the gate id;
    /// when it does not pass, the hint is shown through the notification system. Used by M4 upgrades now and by the Sol
    /// expansion gates later (gate.land.io, gate.travel.outer_sol).
    /// </summary>
    [CreateAssetMenu(menuName = "Xenoarch/Gates/Requirement Gate", fileName = "Gate_")]
    public sealed class GateDefinition : DefinitionAsset
    {
        public const string ResourceFolder = "Gates";
        protected override string DefaultIdPrefix => "gate.";
        [Tooltip("What the gate blocks, for tooling (e.g. 'Land on Io').")] public string action;
        [Tooltip("Hint shown when blocked (empty = built from the missing requirements).")] [TextArea(1, 3)] public string hint;
        [Tooltip("True: any one requirement opens the gate. False: all of them.")] public bool anyOf;
        public List<Requirement> requirements = new List<Requirement>();
    }
}
