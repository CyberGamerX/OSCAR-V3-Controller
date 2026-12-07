using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class TriggerStepInput : MonoBehaviour
{
    [SerializeField] private SerialCommunication communication;
    public TMP_InputField Duration;
    public UnityEngine.UI.Slider Amplitude;
    public void StepInput()
    {
        float duration = float.Parse(Duration.text);
        float amplitude = Amplitude.value;
        CallStepInput(amplitude, duration);
    }

    public async void CallStepInput(float amplitude, float duration)
    {
        try
        {
            var response = await communication.CallFunctionAsync("StepInput", amplitude, duration);

            if (response.Success)
            {
                Debug.Log($"Step Input Triggered");
            }
            else
            {
                Debug.LogWarning($"Failed to Trigger Step Input: {response.Error}");
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"Hardware offset request failed: {ex.Message}");
        }
    }

    public async void StopMotor()
    {
        try
        {
            var response = await communication.CallFunctionAsync("StopMotor");

            if (!response.Success) Debug.LogWarning($"Stop motor failed: {response.Error}");
        }
        catch (Exception ex)
        {
            Debug.LogError($"Stop motor request failed: {ex.Message}");
        }
    }
}
