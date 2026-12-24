using UnityEngine;
using System;

namespace LevelGeneration
{
    public class OrientationSwitcher : MonoBehaviour
    {
        public enum Orientation
        {
            None,
            SameDirection,
            OppositeDirection,
            Perpendicular
        }

        public event Action<Orientation> OrientationChanged;

        [SerializeField] private Camera mainCamera; // optional override; falls back to Camera.main
        [SerializeField] private GameObject whenSameDirectionEnabled;
        [SerializeField] private GameObject whenOppositeDirectionEnabled;
        [SerializeField] private GameObject whenPerpendicularEnabled;
        [SerializeField, Range(0f, 180f)] private float angleTolerance = 45f;

        private Orientation currentOrientation = Orientation.None;
        private Vector3 seenView;

        private void Awake()
        {
            if (mainCamera == null)
            {
                mainCamera = Camera.main;
                if (mainCamera == null)
                {
                    Debug.LogWarning("OrientationSwitcher: No camera assigned and Camera.main is null; switching disabled.", this);
                }
            }
        }

        private void Update()
        {
            if (mainCamera == null)
            {
                return;
            }

            // A long round has over a thousand walls. They never turn, only the camera does.
            var view = mainCamera.transform.forward;
            if (view == seenView)
            {
                return;
            }

            seenView = view;
            var camFlat = Vector3.ProjectOnPlane(view, Vector3.up);
            var selfFlat = Vector3.ProjectOnPlane(transform.forward, Vector3.up);

            if (camFlat.sqrMagnitude <= Mathf.Epsilon || selfFlat.sqrMagnitude <= Mathf.Epsilon)
            {
                SetOrientation(Orientation.None);
                return;
            }

            var angle = Vector3.Angle(camFlat, selfFlat);

            if (Mathf.Abs(angle - 0f) <= angleTolerance)
            {
                SetOrientation(Orientation.SameDirection);
                return;
            }

            if (Mathf.Abs(angle - 180f) <= angleTolerance)
            {
                SetOrientation(Orientation.OppositeDirection);
                return;
            }

            if (Mathf.Abs(angle - 90f) <= angleTolerance)
            {
                SetOrientation(Orientation.Perpendicular);
                return;
            }

            SetOrientation(Orientation.None);
        }

        private void SetOrientation(Orientation orientation)
        {
            // Every frame while the camera turns: two of the parts may be one object, setting them again turns it off and on.
            if (currentOrientation == orientation)
            {
                return;
            }

            bool same = orientation == Orientation.SameDirection;
            bool opposite = orientation == Orientation.OppositeDirection;
            bool perpendicular = orientation == Orientation.Perpendicular;

            SetActiveStates(same, opposite, perpendicular);

            currentOrientation = orientation;
            OrientationChanged?.Invoke(currentOrientation);
        }

        private void SetActiveStates(bool same, bool opposite, bool perpendicular)
        {
            if (whenSameDirectionEnabled != null)
            {
                whenSameDirectionEnabled.SetActive(same);
            }

            if (whenOppositeDirectionEnabled != null)
            {
                whenOppositeDirectionEnabled.SetActive(opposite);
            }

            if (whenPerpendicularEnabled != null)
            {
                whenPerpendicularEnabled.SetActive(perpendicular);
            }
        }
    }
}
