using UnityEngine;

/// <summary>
/// Player locomotion used by Inventory.FreezePlayer for chests and workbenches.
/// Keep your full movement implementation here (or replace this file with your existing one),
/// but preserve this script GUID so scene references stay valid.
/// </summary>
public class CharacterMovementController : MonoBehaviour
{
    public float moveSpeed = 5f;
    public float runSpeed = 8f;
    public bool showDebugLogs = false;

    private CharacterController controller;

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        if (controller == null)
            controller = GetComponentInParent<CharacterController>();
    }

    private void Update()
    {
        if (!enabled)
            return;

        if (controller == null || !controller.enabled)
            return;

        float horizontal = Input.GetAxisRaw("Horizontal");
        float vertical = Input.GetAxisRaw("Vertical");
        Vector3 input = new Vector3(horizontal, 0f, vertical).normalized;

        float speed = Input.GetKey(KeyCode.LeftShift) ? runSpeed : moveSpeed;
        Vector3 worldMove = transform.TransformDirection(input) * speed;

        if (!controller.isGrounded)
            worldMove.y += Physics.gravity.y;

        controller.Move(worldMove * Time.deltaTime);

        if (showDebugLogs && input.sqrMagnitude > 0.01f)
            Debug.Log("CharacterMovementController moving at " + speed);
    }
}
