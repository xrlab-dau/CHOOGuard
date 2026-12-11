// Movement action lifecycle and composite adapted from Unity-Technologies/InputSystem
// 54b1581acb600c1f00998505af19a644795ef9b8 (1.20.2), SimpleDemo samples.
// Input System © 2023 Unity Technologies. Unity Companion License for Unity-dependent
// projects; see foundation-references/InputSystem-LICENSE.md (source-available, not MIT).
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
namespace ChooGuard.App.Fps
{
    [DisallowMultipleComponent,RequireComponent(typeof(CharacterController))]
    public sealed class FirstPersonResponder : MonoBehaviour
    {
        public Camera PlayerCamera;
        public float BodyHeight=1.72f,EyeHeight=1.60f,BodyRadius=.28f;
        public float WalkSpeed=1.8f,SprintSpeed=3.4f,LookDegreesPerPixel=.09f;
        public float InteractionDistance=2.5f;
        public LayerMask InteractionMask=~0;
        public bool EnableJump;
        public float JumpHeight=.35f;
        public bool IsPaused { get; private set; }=true;
        public bool ExternalInputMode { get; private set; }
        public bool SuppressLookInput { get; set; }
        public bool SuppressInteractionInput { get; set; }
        public bool MovementBlocked { get; set; }
        public bool HasFocus { get; private set; }
        public bool HasTarget=>targetBehaviour!=null;
        public IFpsInteraction CurrentInteraction=>target;
        public string CurrentPrompt { get; private set; }="";
        // 두 번째 동작(R, 역무원 열쇠 등). 없으면 빈 문자열, 있으면 "R · 동작".
        public string CurrentSecondaryPrompt { get; private set; }="";
        public string LastFeedback { get; private set; }="";
        public Collider CurrentTargetCollider { get; private set; }
        public CollisionFlags LastCollisionFlags { get; private set; }
        public int SuccessfulInteractions { get; private set; }
        /// <summary>One E press works a handle instead of holding E and moving the mouse (guided play, tests, the tutorial).</summary>
        public bool SimpleControls { get; set; }=true;
        /// <summary>Something heavy in hand (an extinguisher, the hose, the AED): no running.</summary>
        public bool SprintBlocked { get; set; }
        /// <summary>A handle is held now (E down on an <see cref="IFpsHoldInteraction"/>): the mouse moves it instead of the view.</summary>
        public bool Holding=>holding!=null;
        public IFpsHoldInteraction CurrentHold=>holding;
        /// <summary>The target under the crosshair is a handle that holding E would grab now.</summary>
        public bool CurrentHoldable { get; private set; }
        public float PitchDegrees=>pitch;
        public float YawDegrees=>yaw;
        public event Action<bool> PauseChanged;
        public event Action<string> FeedbackChanged;
        /// <summary>E was pressed on a target that refused it (its reason is shown as feedback). The cardiac lesson scores some refusals.</summary>
        public event Action<IFpsInteraction,string> InteractionRefused;
        /// <summary>E or R succeeded on a target. The prompt is the target's own text read before acting, without the "E · " / "R · " key prefix of CurrentPrompt (it often changes afterwards). Practice lessons (PracticeOrderLesson) score these.</summary>
        public event Action<object,string> InteractionPerformed;
        private InputAction moveAction;
        private CharacterController body;
        private MonoBehaviour targetBehaviour;
        private IFpsInteraction target;
        private float yaw,pitch,verticalVelocity;
        private bool interactionHeld,secondaryHeld,jumpHeld,suppressCaptureUntilRelease;
        private IFpsHoldInteraction holding;
        private Collider holdCollider;
        private const float HoldReach=3.2f;
        private int firstCaptureFrame;
        private readonly List<MonoBehaviour> interactionComponents=new List<MonoBehaviour>(8);
        private Collider cachedCollider;
        private MonoBehaviour cachedInteraction;
        private string cachedPromptSource,cachedPrompt,cachedSecondarySource,cachedSecondary;
        private const float MaxStepSeconds=.05f,MaxFrameSeconds=.5f,Gravity=-9.81f;
        private static bool Finite(float f)=>!float.IsNaN(f)&&!float.IsInfinity(f);
        private void Awake()
        {
            // SimpleControls.inputactions up/down/left/right composite, with arrows added
            // as alternate controls of the SAME parts: mixed keys combine, duplicates do not add.
            // Digital mode retains the existing Simulate ClampMagnitude normalization.
            moveAction=new InputAction("Move",InputActionType.Value,expectedControlType:"Vector2");
            moveAction.AddCompositeBinding("2DVector(mode=1)")
                .With("up","<Keyboard>/w").With("up","<Keyboard>/upArrow")
                .With("down","<Keyboard>/s").With("down","<Keyboard>/downArrow")
                .With("left","<Keyboard>/a").With("left","<Keyboard>/leftArrow")
                .With("right","<Keyboard>/d").With("right","<Keyboard>/rightArrow");
            body=GetComponent<CharacterController>();
            body.height=Mathf.Clamp(BodyHeight,1.4f,2.1f);body.radius=Mathf.Clamp(BodyRadius,.2f,.4f);body.center=Vector3.up*(body.height*.5f);body.skinWidth=.025f;body.stepOffset=.28f;body.slopeLimit=45;body.minMoveDistance=0;
            if(PlayerCamera==null){var cameraObject=new GameObject("FirstPersonCamera",typeof(Camera));cameraObject.transform.SetParent(transform,false);PlayerCamera=cameraObject.GetComponent<Camera>();}
            if(!PlayerCamera.transform.IsChildOf(transform))PlayerCamera.transform.SetParent(transform,false);
            PlayerCamera.transform.localPosition=new Vector3(0,Mathf.Clamp(EyeHeight,1.2f,body.height-.05f),0);PlayerCamera.nearClipPlane=.05f;
            // 사물함 글자·문 틈처럼 아주 작은 형상의 반짝임을 줄인다. TAA는 후처리 단계라 후처리를 켠다(기본 볼륨은 중립값이라 색은 바뀌지 않는다).
            var cameraData=UnityEngine.Rendering.Universal.CameraExtensions.GetUniversalAdditionalCameraData(PlayerCamera);cameraData.renderPostProcessing=true;cameraData.antialiasing=UnityEngine.Rendering.Universal.AntialiasingMode.TemporalAntiAliasing;
            yaw=transform.eulerAngles.y;pitch=0;PlayerCamera.transform.localRotation=Quaternion.identity;
        }
        private void OnEnable(){moveAction.Enable();HasFocus=UnityEngine.Application.isFocused;IsPaused=true;firstCaptureFrame=Time.frameCount+1;UnlockPointer();}
        private void OnDisable(){moveAction.Disable();Pause();UnlockPointer();}
        private void OnDestroy(){moveAction?.Dispose();}
        // External input (verification adapter) does not come from this window, so losing OS focus must not pause it.
        private void OnApplicationFocus(bool focused){HasFocus=focused;if(!focused&&!ExternalInputMode){suppressCaptureUntilRelease=true;Pause();}}
        private void OnApplicationPause(bool paused){if(paused&&!ExternalInputMode){suppressCaptureUntilRelease=true;Pause();}}
        private static void UnlockPointer(){Cursor.lockState=CursorLockMode.None;Cursor.visible=true;}
        public void Pause()
        {
            ReleaseHold();bool changed=!IsPaused;IsPaused=true;ClearTarget();UnlockPointer();if(changed)PauseChanged?.Invoke(true);
        }
        public bool Resume(bool capturePointer=true)
        {
            if(!ExternalInputMode&&(!HasFocus||!capturePointer))return false;
            interactionHeld=ExternalInputMode?false:Keyboard.current!=null&&Keyboard.current.eKey.isPressed;
            secondaryHeld=ExternalInputMode?false:Keyboard.current!=null&&Keyboard.current.rKey.isPressed;
            jumpHeld=ExternalInputMode?false:Keyboard.current!=null&&Keyboard.current.spaceKey.isPressed;
            IsPaused=false;if(capturePointer&&!ExternalInputMode){Cursor.lockState=CursorLockMode.Locked;Cursor.visible=false;}
            PauseChanged?.Invoke(false);return true;
        }
        // Explicit root verification adapter. It never synthesizes OS keyboard/mouse events.
        public void SetExternalInputMode(bool enabled){Pause();ExternalInputMode=enabled;}
        public void RestorePhysicalPose(Vector3 position,float yawDegrees,float pitchDegrees)
        {
            if(!Finite(position.x)||!Finite(position.y)||!Finite(position.z)||!Finite(yawDegrees)||!Finite(pitchDegrees))
                throw new ArgumentOutOfRangeException(nameof(position));
            bool enabledBody=body!=null&&body.enabled;
            if(enabledBody)body.enabled=false;
            yaw=Mathf.Repeat(yawDegrees,360);pitch=Mathf.Clamp(pitchDegrees,-85,85);
            transform.SetPositionAndRotation(position,Quaternion.Euler(0,yaw,0));
            if(PlayerCamera!=null)PlayerCamera.transform.localRotation=Quaternion.Euler(pitch,0,0);
            ReleaseHold();verticalVelocity=0;interactionHeld=false;secondaryHeld=false;jumpHeld=false;ClearTarget();
            if(enabledBody)body.enabled=true;
        }
        private void Update()
        {
            var keyboard=Keyboard.current;var mouse=Mouse.current;
            if(keyboard!=null&&keyboard.escapeKey.wasPressedThisFrame){Pause();return;}
            if(ExternalInputMode){if(!IsPaused)RefreshInteraction();return;}
            if(!HasFocus){if(!IsPaused)Pause();return;}
            if(IsPaused)
            {
                if(suppressCaptureUntilRelease){if(mouse==null||!mouse.leftButton.isPressed)suppressCaptureUntilRelease=false;return;}
                if(Time.frameCount>=firstCaptureFrame&&mouse!=null&&mouse.leftButton.wasPressedThisFrame&&(EventSystem.current==null||!EventSystem.current.IsPointerOverGameObject()))Resume();return;
            }
            if(Cursor.lockState!=CursorLockMode.Locked){Pause();return;}
            Vector2 movement=MovementBlocked?Vector2.zero:moveAction.ReadValue<Vector2>();
            if(Time.deltaTime>MaxFrameSeconds){ShowFeedback("긴 화면 지연으로 일시 정지되었습니다. 클릭하여 계속하세요");Pause();return;}
            float wheel=mouse==null?0f:mouse.scroll.ReadValue().y/120f;
            Simulate(movement,mouse==null?Vector2.zero:mouse.delta.ReadValue()*LookDegreesPerPixel,keyboard!=null&&(keyboard.leftShiftKey.isPressed||keyboard.rightShiftKey.isPressed),keyboard!=null&&keyboard.eKey.isPressed,keyboard!=null&&keyboard.spaceKey.isPressed,Time.deltaTime,keyboard!=null&&keyboard.rKey.isPressed,wheel);
        }
        public bool StepInput(Vector2 movement,Vector2 lookDegrees,bool sprint,bool interactHeld,bool jumpPressed,float deltaSeconds,bool secondaryPressed=false,float wheel=0f)
        {
            if(!ExternalInputMode||IsPaused)return false;return Simulate(movement,lookDegrees,sprint,interactHeld,jumpPressed,deltaSeconds,secondaryPressed,wheel);
        }
        private bool Simulate(Vector2 movement,Vector2 look,bool sprint,bool interact,bool jump,float deltaSeconds,bool secondary,float wheel)
        {
            if(IsPaused||body==null||!body.enabled||!Finite(deltaSeconds)||deltaSeconds<=0||deltaSeconds>MaxFrameSeconds||!Finite(movement.x)||!Finite(movement.y)||!Finite(look.x)||!Finite(look.y)||!Finite(wheel))return false;
            if((transform.lossyScale-Vector3.one).sqrMagnitude>.0001f){ShowFeedback("플레이어의 미터 단위 크기 설정을 확인하세요");Pause();return false;}
            // 손잡이를 잡고 있는 동안 마우스는 시점 대신 손잡이를 움직인다.
            var hand=look;
            if(SuppressLookInput||holding!=null)look=Vector2.zero;
            int steps=Mathf.CeilToInt(deltaSeconds/MaxStepSeconds);float dt=deltaSeconds/steps;yaw=Mathf.Repeat(yaw+Mathf.Clamp(look.x,-45,45),360);pitch=Mathf.Clamp(pitch-Mathf.Clamp(look.y,-45,45),-85,85);
            transform.rotation=Quaternion.Euler(0,yaw,0);PlayerCamera.transform.localRotation=Quaternion.Euler(pitch,0,0);
            movement=MovementBlocked?Vector2.zero:Vector2.ClampMagnitude(movement,1);float speed=Mathf.Clamp(sprint&&!SprintBlocked?SprintSpeed:WalkSpeed,0,5);
            bool jumpEdge=jump&&!jumpHeld;jumpHeld=jump;
            LastCollisionFlags=CollisionFlags.None;
            for(int step=0;step<steps;step++)
            {
                if(body.isGrounded&&verticalVelocity<0)verticalVelocity=-2;
                if(step==0&&EnableJump&&jumpEdge&&body.isGrounded)verticalVelocity=Mathf.Sqrt(2*-Gravity*Mathf.Clamp(JumpHeight,0,.8f));
                verticalVelocity=Mathf.Max(-30,verticalVelocity+Gravity*dt);
                var motion=(transform.right*movement.x+transform.forward*movement.y)*speed*dt+Vector3.up*(verticalVelocity*dt);
                var flags=body.Move(motion);LastCollisionFlags|=flags;
                if((flags&CollisionFlags.Above)!=0&&verticalVelocity>0)verticalVelocity=0;if((flags&CollisionFlags.Below)!=0&&verticalVelocity<0)verticalVelocity=-2;
            }
            RefreshInteraction();bool edge=interact&&!interactionHeld&&!SuppressInteractionInput;interactionHeld=interact;
            bool secondaryEdge=secondary&&!secondaryHeld&&!SuppressInteractionInput;secondaryHeld=secondary;
            if(holding!=null)
            {
                if(!interact||SuppressInteractionInput||!InReach(holdCollider))ReleaseHold();
                else holding.Hold(this,hand,wheel,deltaSeconds);
            }
            else if(edge)
            {
                if(!SimpleControls&&target is IFpsHoldInteraction handle&&handle.Holdable(this))BeginHold(handle);
                else TryInteract();
            }
            else if(secondaryEdge)TrySecondary();
            return true;
        }
        private void BeginHold(IFpsHoldInteraction handle)
        {
            holding=handle;holdCollider=CurrentTargetCollider;SuccessfulInteractions++;
            handle.BeginHold(this);
        }
        /// <summary>Lets go of the handle held now (nothing when none is held).</summary>
        public void ReleaseHold()
        {
            if(holding==null)return;
            var handle=holding;holding=null;holdCollider=null;
            string feedback=handle.EndHold(this);
            if(!string.IsNullOrEmpty(feedback))ShowFeedback(feedback);
        }
        private bool InReach(Collider handle)
        {
            if(handle==null||!handle.enabled||!handle.gameObject.activeInHierarchy||PlayerCamera==null)return false;
            var eye=PlayerCamera.transform.position;
            return (handle.bounds.ClosestPoint(eye)-eye).sqrMagnitude<=HoldReach*HoldReach;
        }
        public void RefreshInteraction()
        {
            ClearTarget();if(IsPaused||PlayerCamera==null)return;
            // Preserve legacy self-only filtering and the caller's interaction layer mask.
            if(!NearestSolidRay.TryCast(PlayerCamera.transform.position,PlayerCamera.transform.forward,
                Mathf.Clamp(InteractionDistance,.25f,3),InteractionMask,hitBuffer,transform,null,null,
                out var hit,out bool saturated))
            {
                if(saturated)CurrentPrompt="차폐를 확정할 수 없어 조작을 보류합니다";
                return;
            }
            if(cachedCollider!=hit.collider||cachedInteraction==null)
            {
                cachedCollider=hit.collider;cachedInteraction=null;interactionComponents.Clear();
                hit.collider.GetComponentsInParent(false,interactionComponents);
                foreach(var behaviour in interactionComponents)if(behaviour is IFpsInteraction){cachedInteraction=behaviour;break;}
            }
            if(cachedInteraction==null||!(cachedInteraction is IFpsInteraction candidate))return;
            targetBehaviour=cachedInteraction;target=candidate;CurrentTargetCollider=hit.collider;
            CurrentHoldable=!SimpleControls&&candidate is IFpsHoldInteraction handle&&handle.Holdable(this);
            if(candidate.CanInteract(this,out var reason))
            {
                string source=candidate.InteractionPrompt;
                if(cachedPromptSource!=source){cachedPromptSource=source;cachedPrompt="E · "+source;}
                CurrentPrompt=cachedPrompt;
            }
            else CurrentPrompt=reason??"지금은 사용할 수 없습니다";
            string secondarySource=(cachedInteraction as IFpsSecondaryInteraction)?.SecondaryPrompt;
            if(!string.IsNullOrEmpty(secondarySource))
            {
                if(cachedSecondarySource!=secondarySource){cachedSecondarySource=secondarySource;cachedSecondary="R · "+secondarySource;}
                CurrentSecondaryPrompt=cachedSecondary;
            }
        }
        // Preallocated so the per-frame interaction query stays allocation-free.
        private readonly RaycastHit[] hitBuffer=new RaycastHit[16];
        public bool TryInteract()
        {
            if(IsPaused||SuppressInteractionInput)return false;RefreshInteraction();if(targetBehaviour==null||target==null)return false;
            if(!target.CanInteract(this,out var reason)){if(!string.IsNullOrEmpty(reason))ShowFeedback(reason);InteractionRefused?.Invoke(target,reason);return false;}
            string prompt=target.InteractionPrompt;bool performed=target.TryInteract(this,out var feedback);if(performed){SuccessfulInteractions++;InteractionPerformed?.Invoke(targetBehaviour,prompt);}if(!string.IsNullOrEmpty(feedback))ShowFeedback(feedback);RefreshInteraction();return performed;
        }
        public bool TrySecondary()
        {
            if(IsPaused||SuppressInteractionInput)return false;RefreshInteraction();
            if(!(targetBehaviour is IFpsSecondaryInteraction secondary)||CurrentSecondaryPrompt.Length==0)return false;
            string prompt=secondary.SecondaryPrompt;bool performed=secondary.TrySecondary(this,out var feedback);if(performed){SuccessfulInteractions++;InteractionPerformed?.Invoke(targetBehaviour,prompt);}if(!string.IsNullOrEmpty(feedback))ShowFeedback(feedback);RefreshInteraction();return performed;
        }
        public void ShowFeedback(string message){LastFeedback=message??"";FeedbackChanged?.Invoke(LastFeedback);}
        private void ClearTarget(){target=null;targetBehaviour=null;CurrentTargetCollider=null;CurrentPrompt="";CurrentSecondaryPrompt="";CurrentHoldable=false;}
    }
}
