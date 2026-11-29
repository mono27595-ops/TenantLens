"""A minimal agent using OpenRouter.

The loop: ask the model -> if it wants a tool, run it -> send the result back -> repeat.
"""
import json
import os
from datetime import datetime

from dotenv import load_dotenv
from openai import OpenAI

load_dotenv()

client = OpenAI(
    base_url="https://openrouter.ai/api/v1",
    api_key=os.environ["OPENROUTER_API_KEY"],
)
MODEL = os.getenv("OPENROUTER_MODEL", "openai/gpt-4o-mini")
MAX_STEPS = 6  # safety limit so the loop can never run forever


# ---- 1. Your tools: plain Python functions ----
def get_current_time() -> str:
    return datetime.now().isoformat(timespec="seconds")


def add_numbers(a: float, b: float) -> float:
    return a + b


TOOL_FUNCTIONS = {"get_current_time": get_current_time, "add_numbers": add_numbers}

# ---- 2. Tool descriptions the model can read ----
TOOLS = [
    {
        "type": "function",
        "function": {
            "name": "get_current_time",
            "description": "Get the current local date and time.",
            "parameters": {"type": "object", "properties": {}},
        },
    },
    {
        "type": "function",
        "function": {
            "name": "add_numbers",
            "description": "Add two numbers together.",
            "parameters": {
                "type": "object",
                "properties": {
                    "a": {"type": "number"},
                    "b": {"type": "number"},
                },
                "required": ["a", "b"],
            },
        },
    },
]


# ---- 3. The agent loop ----
def run_agent(user_message: str) -> str:
    messages = [
        {"role": "system", "content": "You are a helpful assistant. Use tools when useful."},
        {"role": "user", "content": user_message},
    ]
    for _ in range(MAX_STEPS):
        response = client.chat.completions.create(
            model=MODEL, messages=messages, tools=TOOLS
        )
        msg = response.choices[0].message
        messages.append(msg)

        if not msg.tool_calls:  # no tool requested -> final answer
            return msg.content

        for call in msg.tool_calls:
            args = json.loads(call.function.arguments or "{}")
            print(f"  [tool] {call.function.name}({args})")
            result = TOOL_FUNCTIONS[call.function.name](**args)
            messages.append(
                {"role": "tool", "tool_call_id": call.id, "content": str(result)}
            )
    return "Stopped: reached the step limit."


if __name__ == "__main__":
    print("Agent ready. Type 'quit' to exit.")
    while True:
        text = input("\nYou: ").strip()
        if text.lower() in {"quit", "exit"}:
            break
        print("Agent:", run_agent(text))
