using Godot;
using System;

public partial class TaskObj : StaticEntity
{
	public enum TaskStates
	{
		Idle,
		Required,
		InProgress,
	}
	public TaskStates TaskState = TaskStates.Idle;

	public void ProgressCancel(){
		if(TaskState == TaskStates.InProgress){
			TaskState = TaskStates.Required;
		}
	}
}
