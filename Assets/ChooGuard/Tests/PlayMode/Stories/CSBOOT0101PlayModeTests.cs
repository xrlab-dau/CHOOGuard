#if UNITY_INCLUDE_TESTS
using System.Collections;
using System.Linq;
using ChooGuard.App.Fps.Shell;
using ChooGuard.App.Fps.TrainDeparture;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace ChooGuard.Tests.PlayMode.Stories
{
    public sealed class CSBOOT0101PlayModeTests
    {
        private Keyboard keyboard;
        private Scene title;
        private InputSettings previousSettings;
        private InputSettings testSettings;

        [UnityTearDown]
        public IEnumerator UnloadTitle()
        {
            if (keyboard != null && keyboard.added) InputSystem.RemoveDevice(keyboard);
            if (previousSettings != null) InputSystem.settings = previousSettings;
            if (testSettings != null) Object.Destroy(testSettings);
            if (title.IsValid() && title.isLoaded)
            {
                SceneManager.SetActiveScene(SceneManager.CreateScene("TitleInputScratch"));
                yield return SceneManager.UnloadSceneAsync(title);
            }
        }

        [UnityTest, Timeout(600000)]
        public IEnumerator TitleMenu_KeyboardNavigatesToPracticeAndOpensCategories()
        {
            yield return SceneManager.LoadSceneAsync(SceneFlow.TitleScene, LoadSceneMode.Single);
            title = SceneManager.GetActiveScene();
            yield return null;
            yield return null;
            Assert.That(title.name, Is.EqualTo(SceneFlow.TitleScene));
            Assert.That(Object.FindObjectsByType<Camera>(FindObjectsSortMode.None)
                .Any(camera => camera.gameObject.scene == title && camera.isActiveAndEnabled), Is.True);

            var view = Object.FindFirstObjectByType<DepartureGameView>();
            Assert.That(view, Is.Not.Null);
            Assert.That(view.MenuVisible, Is.True);
            var systems = Object.FindObjectsByType<EventSystem>(FindObjectsSortMode.None);
            Assert.That(systems, Has.Length.EqualTo(1));
            var events = EventSystem.current;
            Assert.That(events, Is.SameAs(systems[0]));
            Assert.That(events.currentInputModule, Is.TypeOf<InputSystemUIInputModule>());
            Assert.That(Object.FindObjectsByType<StandaloneInputModule>(FindObjectsSortMode.None), Is.Empty);
            var module = (InputSystemUIInputModule)events.currentInputModule;
            Assert.That(Object.FindObjectsByType<InputSystemUIInputModule>(FindObjectsSortMode.None),
                Is.EqualTo(new[] { module }));
            Assert.That(module.actionsAsset, Is.Not.Null);
            foreach (var reference in new[] { module.point, module.leftClick, module.move, module.submit })
            {
                Assert.That(reference, Is.Not.Null);
                Assert.That(reference.action, Is.Not.Null);
                Assert.That(reference.action.enabled, Is.True);
                Assert.That(reference.action.bindings, Is.Not.Empty);
                Assert.That(reference.action.actionMap.asset, Is.SameAs(module.actionsAsset));
            }

            var selected = events.currentSelectedGameObject;
            Assert.That(selected, Is.Not.Null);
            Assert.That(selected.name, Is.EqualTo("실습하기"));
            var canvas = selected.GetComponentInParent<Canvas>();
            Assert.That(canvas, Is.Not.Null);
            Assert.That(canvas.transform.IsChildOf(view.transform), Is.True);
            Assert.That(canvas.renderMode, Is.EqualTo(RenderMode.ScreenSpaceOverlay));
            Assert.That(canvas.GetComponent<GraphicRaycaster>().isActiveAndEnabled, Is.True);

            var buttons = view.GetComponentsInChildren<Button>();
            var practice = buttons.Single(button => button.name == "비상상황 연습");
            // A batch-mode editor has no focused Game view to receive keyboard events.
            var settings = InputSystem.settings;
            previousSettings = settings.hideFlags == HideFlags.HideAndDontSave ? Object.Instantiate(settings) : settings;
            testSettings = Object.Instantiate(previousSettings);
            testSettings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            testSettings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            InputSystem.settings = testSettings;
            keyboard = InputSystem.AddDevice<Keyboard>();
            for (int step = 0; step < buttons.Length && events.currentSelectedGameObject != practice.gameObject; step++)
                yield return PressAndRelease(Key.DownArrow);
            Assert.That(events.currentSelectedGameObject, Is.SameAs(practice.gameObject),
                "The practice button must be reachable from the initial focus with the down arrow.");
            yield return PressAndRelease(Key.Enter);
            var categories = view.GetComponentsInChildren<Button>();
            Assert.That(categories.Select(button => button.name), Does.Contain("환자 발생").And.Contain("돌아가기"));
            Assert.That(categories.Any(button => button.gameObject == events.currentSelectedGameObject), Is.True);
        }

        private IEnumerator PressAndRelease(Key key)
        {
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(key));
            yield return null;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            yield return null;
        }
    }
}
#endif
